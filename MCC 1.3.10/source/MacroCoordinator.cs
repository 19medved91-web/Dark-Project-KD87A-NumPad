using System;
using System.Collections.Generic;
namespace MedvedControl.EventProtocol
{
    internal sealed partial class EventController
    {
        private sealed class MacroRequest
        {
            internal readonly MacroObject Object;
            internal readonly byte Profile,Slot;
            internal int Key {get{return Slot;}}
            internal MacroRequest(MacroObject value,byte profile,byte slot){Object=value;Profile=profile;Slot=slot;}
        }
        private sealed partial class Link
        {
            internal readonly SortedDictionary<int,MacroRequest> MacroPending=new SortedDictionary<int,MacroRequest>();
            internal readonly Dictionary<int,uint> MacroConfirmed=new Dictionary<int,uint>();
            internal readonly Dictionary<int,MacroObject> MacroConfirmedObjects=new Dictionary<int,MacroObject>();
            internal readonly Dictionary<int,MacroBindingInfo[]> MacroBindings=new Dictionary<int,MacroBindingInfo[]>();
            internal readonly Dictionary<int,bool> MacroBodies=new Dictionary<int,bool>();
            internal MacroRequest MacroActive;
            internal MacroTransfer MacroTransfer;
            internal uint MacroMapId;
            internal bool MacroCancel,MacroAborting;
            internal string MacroError;
        }
        private static void ClearMacroActive(Link l){l.MacroActive=null;l.MacroTransfer=null;l.MacroCancel=false;l.MacroAborting=false;}
        private static void InvalidateMacro(Link l){ClearMacroActive(l);l.MacroConfirmed.Clear();l.MacroConfirmedObjects.Clear();l.MacroBindings.Clear();l.MacroBodies.Clear();}
        private static void CancelMacroWork(Link l){InvalidateMacro(l);l.MacroPending.Clear();}
        internal string MacroError(string id){Link l;return links.TryGetValue(id,out l)?l.MacroError:null;}
        internal uint MacroCapacity(string id)
        {
            Link l;return links.TryGetValue(id,out l)&&l.Capabilities!=null&&l.Capabilities.DirectMacroKeys?l.Capabilities.MaxMacroBytes:0;
        }
        // Last capability enables an explicit retry; SaveRequested rediscovers
        // INFO/CAPS before any write whenever the connection is not confirmed.
        internal bool MacroDirectKeys(string id){Link l;return links.TryGetValue(id,out l)&&l.Capabilities!=null&&l.Capabilities.DirectMacroKeys;}
        internal bool MacroHasWork(string id,byte profile,byte slot)
        {
            Link l;return profile==0&&slot<MacroObject.Limit&&links.TryGetValue(id,out l)&&(l.MacroPending.ContainsKey(slot)||(l.MacroActive!=null&&l.MacroActive.Key==slot));
        }
        internal bool ConfirmedMacro(string id,byte slot,MacroObject expected,out uint revision,out MacroBindingInfo[] bindings,out bool bodyStored)
        {
            revision=0;bindings=null;bodyStored=false;Link l;MacroObject actual;
            if(!links.TryGetValue(id,out l)||!l.Known||l.MacroPending.ContainsKey(slot)||(l.MacroActive!=null&&l.MacroActive.Key==slot)||
                !l.MacroConfirmedObjects.TryGetValue(slot,out actual)||!Object.ReferenceEquals(actual,expected)||!l.MacroConfirmed.TryGetValue(slot,out revision))return false;
            l.MacroBindings.TryGetValue(slot,out bindings);l.MacroBodies.TryGetValue(slot,out bodyStored);return true;
        }
        internal void MacroSaveRequested(string id,MacroObject value,byte profile,byte slot)
        {
            Link l;if(stopped||!links.TryGetValue(id,out l))return;
            if(value==null||profile!=0||slot>=MacroObject.Limit||value.Id!=slot||value.Target!=l.Target)throw new ArgumentException("Explicit macro library ID required");
            if(l.MacroMapId!=0&&l.MacroMapId!=value.MapId)throw new ArgumentException("Key map changed");
            l.MacroMapId=value.MapId;var request=new MacroRequest(value,profile,slot);
            l.MacroPending[slot]=request;l.MacroConfirmed.Remove(slot);l.MacroConfirmedObjects.Remove(slot);l.Error=l.MacroError=null;
            if(l.Waiting!=null)return;if(!l.Known)Send(id,l,1,0,new byte[0]);else Next(id,l);
        }
        internal void CancelMacroSave(string id,byte profile,byte slot)
        {
            Link l;if(stopped||profile!=0||!links.TryGetValue(id,out l))return;
            l.MacroPending.Remove(slot);if(l.MacroActive==null||l.MacroActive.Key!=slot)return;
            l.MacroCancel=true;l.MacroConfirmed.Remove(slot);l.MacroConfirmedObjects.Remove(slot);
        }
        private void NextMacro(string id,Link l)
        {
            if(stopped||l.Waiting!=null||l.MacroActive!=null||l.MacroPending.Count==0)return;
            var caps=l.Capabilities;
            if(caps==null||!caps.DirectMacroKeys||caps.MacroSchema!=3||caps.MaxMacroBytes!=6096){CancelMacroWork(l);l.Error="Новая библиотека макросов не поддерживается этой прошивкой.";return;}
            if(l.Transaction==uint.MaxValue){CancelMacroWork(l);l.Error="Transaction id exhausted";return;}
            foreach(MacroRequest request in l.MacroPending.Values){l.MacroActive=request;break;}
            l.MacroPending.Remove(l.MacroActive.Key);
            // One global native library; ID selection belongs to the edit, not INFO.
            Send(id,l,12,0,new byte[]{0,0});
        }
        private void MacroChunk(string id,Link l)
        {
            if(l.MacroTransfer.ReadyToCommit)Send(id,l,18,l.Transaction,new byte[0]);
            else Send(id,l,17,l.Transaction,l.MacroTransfer.ChunkPayload());
        }
        private void MacroBegin(string id,Link l)
        {
            if(l.Transaction==uint.MaxValue){CancelMacroWork(l);l.Error=l.MacroError="Transaction id exhausted";return;}
            l.Transaction++;Send(id,l,16,l.Transaction,l.MacroTransfer.BeginPayload());
        }
        private void FinishMacro(string id,Link l)
        {
            if(!l.MacroCancel&&l.MacroTransfer!=null&&l.MacroTransfer.Completed){
                l.MacroConfirmed[l.MacroActive.Key]=l.MacroTransfer.ConfirmedRevision;l.MacroConfirmedObjects[l.MacroActive.Key]=l.MacroActive.Object;
                l.MacroBindings[l.MacroActive.Key]=l.MacroTransfer.Bindings;l.MacroBodies[l.MacroActive.Key]=l.MacroTransfer.BodyStored;
            }
            ClearMacroActive(l);l.Waiting=null;Next(id,l);
        }
        private bool ReplyMacro(string id,Link l,byte[] request,byte[] packet)
        {
            if(l.MacroActive==null)return false;
            byte op=request[5];if(op!=12&&op!=16&&op!=17&&op!=18&&op!=19&&!(op==20&&l.MacroAborting))return false;
            if(op==20){
                if(packet[7]!=1){CommandFailed(id,l.Connection,Wire.U32(request,8),"Invalid macro abort receipt");return true;}
                FinishMacro(id,l);return true;
            }
            if(op==12){
                if(l.MacroCancel){FinishMacro(id,l);return true;}
                MacroMetadata metadata;MacroTransfer transfer=null;
                if(!MacroMetadata.TryRead(request,packet,l.Target,l.MacroActive.Object.MapId,out metadata)||
                    !MacroTransfer.TryCreate(l.MacroActive.Object,metadata,l.Capabilities,out transfer)){
                    l.MacroError=transfer==null?"Чтение библиотеки макросов не подтверждено.":transfer.Error;
                    CommandFailed(id,l.Connection,Wire.U32(request,8),l.MacroError);return true;
                }
                l.MacroTransfer=transfer;l.Waiting=null;
                if(transfer.Completed)FinishMacro(id,l);
                else if(transfer.ReadyToBegin)MacroBegin(id,l);
                else Send(id,l,19,0,transfer.ReadPayload());
                return true;
            }
            bool accepted=op==16?l.MacroTransfer.AcceptBegin(request,packet):op==17?l.MacroTransfer.AcceptChunk(request,packet):
                op==18?l.MacroTransfer.AcceptCommit(request,packet):l.MacroTransfer.AcceptRead(request,packet);
            if(!accepted){
                l.MacroError=l.MacroTransfer.Error??"Операция с библиотекой макросов не подтверждена.";
                CommandFailed(id,l.Connection,Wire.U32(request,8),l.MacroError);return true;
            }
            l.Waiting=null;
            if(l.MacroCancel){
                if(op==16||op==17){l.MacroAborting=true;Send(id,l,20,l.Transaction,new byte[0]);}
                else FinishMacro(id,l);
            }else if(op==16||op==17)MacroChunk(id,l);
            else if(l.MacroTransfer.Completed)FinishMacro(id,l);
            else if(l.MacroTransfer.ReadyToBegin)MacroBegin(id,l);
            else Send(id,l,19,0,l.MacroTransfer.ReadPayload());
            return true;
        }
    }
}
