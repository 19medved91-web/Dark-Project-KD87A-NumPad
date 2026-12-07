using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MedvedControl.EventProtocol;

namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private DisplayResourcesStatus portableStatus;
        private StoreCatalog portableCatalog;
        private CancellationTokenSource portableCancellation;
        private int portableRequest;
        private bool portableAttempted;

        private void ForgetPortableTheme()
        {
            portableStatus=null;
            PausePortableTheme();
        }
        private async void PausePortableTheme()
        {
            portableAttempted=false;
            if(portableCancellation!=null){portableCancellation.Cancel();portableCancellation=null;}
            if(portableCatalog==null)return;
            portableCatalog=null;
            if(!closing&&interfaceUsable){
                try{await web.ExecuteScriptAsync("window.__nativeThemeMatch&&window.__nativeThemeMatch(null)");}
                catch(Exception){/* The WebView can close or restart during a lookup. */}
            }
        }
        private void UpdatePortableThemeVisibility()
        {
            if(portableStatus==null||closing||!interfaceUsable)return;
            if(!Visible||WindowState==FormWindowState.Minimized){PausePortableTheme();return;}
            if(!portableAttempted)ResolvePortableTheme();
        }
        private async void ResolvePortableTheme()
        {
            portableAttempted=true;
            var status=portableStatus;
            var cancellation=CancellationTokenSource.CreateLinkedTokenSource(softwareUpdateCancellation.Token);
            portableCancellation=cancellation;
            var token=cancellation.Token;
            int request=++portableRequest;
            try{
                StoreCatalog catalog=await LoadStoreCatalog();
                token.ThrowIfCancellationRequested();
                if(catalog==null||status.Total<64832||status.Total>MaxStoreThemeBytes)return;
                var ids=await Task.Run(()=>PublishedPackageMatches(catalog,status,token),token);
                token.ThrowIfCancellationRequested();
                if(ids.Count>1)return;
                portableCatalog=catalog;
                var message=new {requestId=request,connection=installedThemeConnection,revision=catalog.Revision,
                    crc32=status.Crc.ToString("X8"),bytes=status.Total,
                    format=serviceTransport.Controller.StoreThemeFormat(installedThemePath),
                    matchedIds=ids,themes=catalog.Themes.Where(t=>!ids.Contains(t.id)&&!catalog.HasIndexedDefaults(t)).ToArray()};
                await web.ExecuteScriptAsync("window.__nativeThemeMatch&&window.__nativeThemeMatch("+Program.Json.Serialize(message)+")");
            }catch(OperationCanceledException){}
            catch(Exception error){if(!closing)LogWindowError("Определение темы магазина",error);}
            finally{
                if(portableCancellation==cancellation)portableCancellation=null;
                cancellation.Dispose();
            }
        }
        private static HashSet<string> PublishedPackageMatches(StoreCatalog catalog,DisplayResourcesStatus status,CancellationToken token)
        {
            var matches=new HashSet<string>(StringComparer.Ordinal);
            foreach(var pair in catalog.ThemePackages(status.Total)){
                token.ThrowIfCancellationRequested();
                try{
                    byte[] data=ReadStoreFile(catalog,pair.Value,token);
                    if(data.LongLength==status.Total&&data.Length>=4&&data[0]=='M'&&data[1]=='T'&&data[2]=='H'&&data[3]=='1'&&Wire.Crc(data,data.Length)==status.Crc)
                        matches.Add(pair.Key);
                }catch(System.IO.IOException){token.ThrowIfCancellationRequested();}
                catch(System.IO.InvalidDataException){token.ThrowIfCancellationRequested();}
            }
            return matches;
        }
        private async Task AcceptPortableTheme(Dictionary<string,object> message)
        {
            object request,revision,id;
            if(portableStatus==null||portableCatalog==null||installedThemeState!="installed"||
                !message.TryGetValue("requestId",out request)||!(request is int)||(int)request!=portableRequest||
                !message.TryGetValue("revision",out revision)||!String.Equals(revision,portableCatalog.Revision)||
                !message.TryGetValue("id",out id))return;
            var theme=portableCatalog.Themes.FirstOrDefault(t=>t.id==id as string);
            portableCatalog=null;
            if(theme==null)return;
            var status=portableStatus;portableStatus=null;
            await PublishInstalledTheme("installed",status,new InstalledThemeName{Id=theme.id,Name=theme.title});
        }
    }
}
