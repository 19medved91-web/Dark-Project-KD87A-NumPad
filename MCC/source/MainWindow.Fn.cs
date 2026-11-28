using System;
using System.Collections.Generic;
using MedvedControl.EventProtocol;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private FnUiBridge serviceFn;
        private void SaveFnFromUi(Dictionary<string,object> message)
        {
            if(Program.TestMode||closing||serviceFn==null||serviceDiscovery==null){
                object id;int requestId=message.TryGetValue("requestId",out id)&&id is int?(int)id:0;
                PublishFnResult(new FnUiResult(requestId,"error",0,"unavailable"));return;
            }
            serviceFn.Submit(message,serviceDiscovery.Entries);
            PublishService();
        }
        private async void PublishFnResult(FnUiResult result)
        {
            if(closing||IsDisposed||web.CoreWebView2==null)return;
            try{await web.ExecuteScriptAsync("window.__nativeFnResult&&window.__nativeFnResult("+Program.Json.Serialize(result)+")");}
            catch(Exception){ /* A lost UI acknowledgement does not prove a failed device commit. */ }
        }
    }
}
