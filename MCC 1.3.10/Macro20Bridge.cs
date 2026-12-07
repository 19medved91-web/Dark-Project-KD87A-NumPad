using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MedvedControl.EventProtocol;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private bool macro20Busy,macro20BindingsLoaded;
        private readonly Dictionary<int,Macro20Binding> numMacroBindings=new Dictionary<int,Macro20Binding>();

        private static Macro20Binding ParseMacroBinding(object raw,bool num)
        {
            var value=raw as Dictionary<string,object>;object keys,fn;
            if(value==null||!value.TryGetValue("keys",out keys)||!(keys is IList)||
                !value.TryGetValue("fn",out fn)||!(fn is bool))throw new ArgumentException("Не задано сочетание макроса.");
            IList list=(IList)keys;
            if(list.Count<1||list.Count>(num?21:88)||num&&(bool)fn)throw new ArgumentException("Недопустимое сочетание макроса.");
            var binding=new Macro20Binding{keys=new int[list.Count],fn=(bool)fn,
                mode=(byte)NumRgbInt(value,"mode",0,4),repeat=(byte)NumRgbInt(value,"repeat",1,255)};
            for(int i=0;i<list.Count;i++){
                if(!(list[i] is int))throw new ArgumentException("Недопустимая физическая клавиша макроса.");
                int key=(int)list[i];
                if(num?key<0||key>=21:!KdKeyMap.MacroKey(key)||binding.fn&&KdKeyMap.ReservedFn(key))
                    throw new ArgumentException("Сочетание содержит недоступную или системную клавишу.");
                binding.keys[i]=key;
            }
            Array.Sort(binding.keys);
            for(int i=1;i<binding.keys.Length;i++)if(binding.keys[i]==binding.keys[i-1])throw new ArgumentException("Клавиша повторяется в сочетании макроса.");
            return binding;
        }
        private static bool MacroSubset(int[] a,int[] b)
        {foreach(int key in a)if(Array.BinarySearch(b,key)<0)return false;return true;}
        private void CheckNumMacroBinding(int id,Macro20Binding binding)
        {
            if(binding==null)return;
            foreach(var pair in numMacroBindings)if(pair.Key!=id&&(MacroSubset(pair.Value.keys,binding.keys)||MacroSubset(binding.keys,pair.Value.keys)))
                throw new ArgumentException("Сочетание NumPad пересекается с макросом M"+pair.Key+".");
        }
        private static IList MacroRows(object data)
        {
            var root=data as Dictionary<string,object>;object raw;
            var macros=root!=null&&root.TryGetValue("macros",out raw)?raw as Dictionary<string,object>:null;
            return macros!=null&&macros.TryGetValue("library",out raw)?raw as IList:null;
        }
        // Only native-confirmed NUM bindings enter Data. Generic preference
        // saves cannot restore an older trigger snapshot over a completed bind.
        private void NormalizeMacro20Config(object data)
        {
            IList rows=MacroRows(data);if(rows==null)return;
            var present=new HashSet<int>();
            foreach(object raw in rows){
                var row=raw as Dictionary<string,object>;object value;
                if(row==null||!row.TryGetValue("id",out value)||!(value is int))continue;
                int id=(int)value;if(id<1||id>20||!present.Add(id))continue;
                var bindings=row.TryGetValue("macro20Bindings",out value)?value as Dictionary<string,object>:null;
                if(!macro20BindingsLoaded&&bindings!=null&&bindings.TryGetValue("NUM",out value)&&value!=null){
                    try{var binding=ParseMacroBinding(value,true);CheckNumMacroBinding(id,binding);numMacroBindings[id]=binding;}catch(ArgumentException){}
                }
                if(bindings==null){bindings=new Dictionary<string,object>();row["macro20Bindings"]=bindings;}
                Macro20Binding actual;bindings["NUM"]=numMacroBindings.TryGetValue(id,out actual)?actual.Copy():null;
            }
            var removed=new List<int>();foreach(int id in numMacroBindings.Keys)if(!present.Contains(id))removed.Add(id);
            foreach(int id in removed)numMacroBindings.Remove(id);
            macro20BindingsLoaded=true;numMacroBindingKey=NumMacroBindingSignature();
        }
        private async Task StoreNumMacroBinding(int id,Macro20Binding binding)
        {
            CheckNumMacroBinding(id,binding);
            string json=await web.ExecuteScriptAsync("window.__desktop.exportData()");object data=Program.Json.DeserializeObject(json);
            IList rows=MacroRows(data);bool exists=false;
            if(rows!=null)foreach(object raw in rows){var row=raw as Dictionary<string,object>;object value;
                if(row!=null&&row.TryGetValue("id",out value)&&value is int&&(int)value==id){exists=true;break;}}
            if(!exists)throw new IOException("Макрос удалён из общей библиотеки ПО.");
            Macro20Binding previous;numMacroBindings.TryGetValue(id,out previous);
            if(binding==null)numMacroBindings.Remove(id);else numMacroBindings[id]=binding.Copy();
            Exception failure=null;
            try{await SaveConfig(data);}catch(Exception ex){failure=ex;}
            if(failure!=null){if(previous==null)numMacroBindings.Remove(id);else numMacroBindings[id]=previous;numMacroBindingKey=NumMacroBindingSignature();throw failure;}
        }
        private void Macro20Endpoint(out string path,out uint connection)
        {
            path=null;connection=0;int count=0;
            if(serviceTransport==null||serviceDiscovery==null)throw new IOException("Подключите KD87A для работы с макросами.");
            foreach(var entry in serviceDiscovery.Entries)if(entry.Target==1){path=entry.Path;count++;}
            if(count!=1)throw new IOException("Для библиотеки макросов подключите одну KD87A.");
            connection=serviceTransport.Controller.Connection(path);
            if(connection==0)throw new IOException("KD87A ещё не подтвердила подключение.");
        }
        private async Task<Macro20Client> OpenMacro20(string path,uint connection,CancellationToken token)
        {
            var controller=serviceTransport.Controller;
            for(int attempt=0;!controller.BeginKeyRemap(path,connection);attempt++){
                token.ThrowIfCancellationRequested();
                if(attempt>=200||controller.Connection(path)!=connection)throw new IOException("Канал макросов KD занят или изменился.");
                await Task.Delay(25,token);
            }
            return new Macro20Client(async body=>{
                byte[] packet=await KdKeyRemapCall(path,connection,43,body);
                if(packet==null||packet.Length!=64||packet[7]<1||packet[7]>32)throw new InvalidDataException("KD вернула неверный ответ макросов.");
                var reply=new byte[packet[7]];Array.Copy(packet,28,reply,0,reply.Length);return reply;
            },()=>controller.Connection(path)==connection?controller.KeyRemapEpoch(path):null,token);
        }
        private void CloseMacro20(string path,uint connection)
        {if(serviceTransport!=null)serviceTransport.Controller.EndKeyRemap(path,connection);}
        private async Task PublishMacro20(int id,int macroId,string target,uint requested,uint actual,string status,
            string message,Macro20Snapshot snapshot,Macro20Binding binding,bool removeLocal,bool unsupported=false)
        {
            if(closing||IsDisposed||web==null||web.CoreWebView2==null)return;
            object info=unsupported?(object)new{supported=false}:(snapshot==null?null:snapshot.Info);
            try{await web.ExecuteScriptAsync("window.__nativeMacro20Result&&window.__nativeMacro20Result("+Program.Json.Serialize(new{
                requestId=id,macroId,target,connection=requested,actualConnection=actual,epoch=snapshot==null?null:snapshot.Info.epoch,
                status,message,error=status=="error"?message:null,info,bodyStored=snapshot!=null&&snapshot.Library.HasBody(macroId-1),binding,removeLocal})+")");}catch(Exception){}
        }
        private async Task Macro20FromUi(Dictionary<string,object> message)
        {
            object raw;int id=message.TryGetValue("requestId",out raw)&&raw is int?(int)raw:0;
            if(id<1||closing||Program.TestMode||Program.OfflineUi)return;
            string target="KD",action=null,path=null,error=null,expected=null;uint requested=0,connection=0;int macroId=1;
            bool owns=false,lease=false,unsupported=false,removeLocal=false;Macro20Snapshot result=null;Macro20Binding binding=null;
            try{
                requested=NumRgbUint(message,"connection",true);
                if(!message.TryGetValue("target",out raw)||!(raw is string)||((string)raw!="KD"&&(string)raw!="NUM"))throw new ArgumentException("Не выбрано устройство запуска макроса.");
                target=(string)raw;macroId=NumRgbInt(message,"macroId",1,20);
                if(!message.TryGetValue("action",out raw)||!(raw is string))throw new ArgumentException("Не выбрана операция с макросом.");action=(string)raw;
                if(action!="inspect"&&action!="save"&&action!="bind"&&action!="unbind"&&action!="delete"&&action!="stop")throw new ArgumentException("Неизвестная операция с макросом.");
                if(message.TryGetValue("epoch",out raw))expected=raw as string;
                if(FirmwareBusy||lightingOperation!=null||driverBusy)throw new IOException("Дождитесь завершения операции с устройством.");
                Macro20Endpoint(out path,out connection);
                if(action!="inspect"&&(requested!=connection||String.IsNullOrEmpty(expected)||expected!=serviceTransport.Controller.KeyRemapEpoch(path)))
                    throw new IOException("Прочитайте актуальную библиотеку KD перед изменением макроса.");
                macro20Busy=true;owns=true;
                await PauseNumMacroRelay(false);
                await PublishMacro20(id,macroId,target,requested,connection,"pending","Ожидание подтверждения KD…",null,null,false);
                PublishService();
                var client=await OpenMacro20(path,connection,CancellationToken.None);lease=true;
                if(action=="save"){
                    object bodyRaw;IList list=message.TryGetValue("body",out bodyRaw)?bodyRaw as IList:null;
                    if(list==null||list.Count>Macro20Client.Maximum-464)throw new ArgumentException("Неверный размер тела макроса.");
                    byte[] body=NumRgbByteList(message,"body",list.Count,0,255);Macro20Library.ValidateBody(body);
                    result=await client.Edit(macroId-1,"save",body,null,expected);
                }else if(action=="bind"&&target=="KD"){
                    if(!message.TryGetValue("binding",out raw))throw new ArgumentException("Не задано сочетание.");
                    result=await client.Edit(macroId-1,"bind",null,ParseMacroBinding(raw,false),expected);
                }else if(action=="unbind"&&target=="KD"||action=="delete")result=await client.Edit(macroId-1,action,null,null,expected);
                else if(action=="stop")result=await client.Stop(false);
                else result=await client.Read();
                if(action=="bind"&&target=="NUM"){
                    if(!result.Library.HasBody(macroId-1))throw new IOException("Сначала запишите тело макроса в KD87A.");
                    if(!message.TryGetValue("binding",out raw))throw new ArgumentException("Не задано сочетание NumPad.");
                    binding=ParseMacroBinding(raw,true);await StoreNumMacroBinding(macroId,binding);
                }else if(action=="unbind"&&target=="NUM"||action=="delete")await StoreNumMacroBinding(macroId,null);
                if(target=="KD")binding=result.Library.Binding(macroId-1);
                else{Macro20Binding num;binding=numMacroBindings.TryGetValue(macroId,out num)?num.Copy():null;}
                removeLocal=action=="delete";
            }catch(NotSupportedException ex){unsupported=true;error=ex.Message;}
            catch(Exception ex){error=ex.Message;}
            finally{
                if(lease)CloseMacro20(path,connection);
                if(owns){macro20Busy=false;numMacroPaused=false;numMacroAttempt=null;}
            }
            await PublishMacro20(id,macroId,target,requested,connection,error==null?"ok":"error",error??
                (action=="delete"?"Макрос удалён из KD87A и общей библиотеки ПО; память NumPad не используется.":target=="NUM"?"Макрос хранится в KD87A. Запуск NumPad выполняется через ПО в трее.":"Библиотека макросов KD87A подтверждена."),result,binding,removeLocal,unsupported);
            if(owns){PublishService();ObserveNumMacroRelay();}
        }
    }
}
