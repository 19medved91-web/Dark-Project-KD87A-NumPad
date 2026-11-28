using System;
using System.Collections.Generic;
namespace MedvedControl.EventProtocol
{
 internal sealed partial class EventController
 {
  private sealed class NumObservation {internal byte State;internal Func<bool> Current;}
  private readonly Dictionary<string,NumObservation> numObservations=new Dictionary<string,NumObservation>(StringComparer.OrdinalIgnoreCase);
  private byte hostNumState;
  private sealed partial class Link {internal bool NumPending,NumConfirmed;internal byte NumHostState;}
  private static bool HasHostNum(Link l)
  {return l.StockTransport&&l.Target==1&&l.Known&&l.Error==null&&l.Capabilities!=null&&l.Capabilities.NumPresence&&l.Capabilities.ExpandedStoreTheme;}
  internal void HostNumPresence(bool present)
  {
   byte state=(byte)(present?2:1);
   if(stopped||hostNumState==state)return;
   hostNumState=state;
   foreach(var pair in links)if(HasHostNum(pair.Value))
   {
    pair.Value.NumConfirmed=false;
    if(pair.Value.Waiting==null&&!kdFirmwareMaintenance)Next(pair.Key,pair.Value);
   }
  }
  internal void NumPresence(string path,byte state,Func<bool> current)
  {
   if(stopped||String.IsNullOrEmpty(path)||state>2||current==null||!current())return;
   foreach(var old in new List<KeyValuePair<string,NumObservation>>(numObservations))if(!old.Value.Current())numObservations.Remove(old.Key);
   numObservations[path]=new NumObservation{State=state,Current=current};
   Link l;if(!links.TryGetValue(path,out l)||l.Target!=1||HasHostNum(l))return;
   l.NumPending=true;l.NumConfirmed=false;
   if(l.Waiting!=null||kdFirmwareMaintenance)return;
   if(!l.Known)Send(path,l,1,0,new byte[0]);else Next(path,l);
  }
  internal bool NumPresenceConfirmed(string path){Link l;return links.TryGetValue(path,out l)&&l.Known&&l.NumConfirmed&&!l.NumPending;}
  private bool NextNum(string id,Link l)
  {
   if(!l.Known||l.Waiting!=null||l.Orphan!=0||l.FnActive||l.MacroActive!=null)return false;
   if(HasHostNum(l)){
    l.NumPending=false;
    if(hostNumState==0||l.NumHostState==hostNumState)return false;
    Send(id,l,28,0,new byte[]{1,hostNumState,0,0});return true;
   }
   if(!l.NumPending)return false;
   l.NumPending=false;NumObservation o;
   if(l.Target!=1||l.Capabilities==null||!l.Capabilities.NumPresence||!numObservations.TryGetValue(id,out o)||!o.Current())return false;
   Send(id,l,28,0,new byte[]{1,o.State,0,0});return true;
  }
  private bool ReplyNum(string id,Link l,byte[] q,byte[] reply)
  {
   if(q[5]!=28)return false;
   bool valid=reply[7]==8&&reply[29]==1&&reply[30]==1&&reply[31]==0;
   for(int i=0;i<4&&valid;i++)valid=q[28+i]==reply[32+i];
   if(!valid){CommandFailed(id,l.Connection,Wire.U32(q,8),"Invalid NUM presence receipt");return true;}
   l.Waiting=null;
   if(HasHostNum(l)){
    l.NumHostState=q[29];
    l.NumConfirmed=l.NumHostState==hostNumState;
   }else{
    NumObservation o;l.NumConfirmed=!l.NumPending&&numObservations.TryGetValue(id,out o)&&o.Current();
   }
   Next(id,l);return true;
  }
  private void CloseHostNum()
  {
   if(kdFirmwareMaintenance)return;
   foreach(var pair in links)if(HasHostNum(pair.Value)&&pair.Value.NumHostState==2&&pair.Value.Waiting==null)
    Send(pair.Key,pair.Value,28,0,new byte[]{1,0,0,0});
  }
 }
}
