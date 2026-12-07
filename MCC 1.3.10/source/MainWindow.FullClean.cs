using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using MedvedControl.Firmware;
using MedvedControl.EventProtocol;
namespace MedvedControl
{
    internal sealed partial class MainWindow
    {
        private const string CleanupResource="kd-clean.md";
        private const string GmsCleanupResource="kd-clean-gms.md";
        private bool cleanupPreparing;
        private sealed class CleanupAttempt
        {
            internal string Model,Stage="Определение модели",ResourceSha256,ErrorDetails,ServicePath;
            internal KdUsbLocation Source;
            internal uint Connection,ExpectedJedec,ServiceConnection;
            internal byte[] Response;
            internal bool DiagnosticSaved;
        }
        private CleanupAttempt cleanupAttempt;

        private string ChooseCleanupModel()
        {
            using(var dialog=new Form{Text="Модель KD87A для полной очистки",Width=440,Height=230,
                FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,
                MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false}){
                var label=new Label{Left=16,Top=16,Width=390,Height=64,
                    Text="Модель KD87A не определена. Выберите её явно перед стиранием внутренней памяти."};
                var models=new ComboBox{Left=16,Top=84,Width=390,DropDownStyle=ComboBoxStyle.DropDownList};
                models.Items.AddRange(new object[]{"Выберите модель…","GMS","GAM"});models.SelectedIndex=0;
                var accept=new Button{Text="Продолжить",Left=184,Top=132,Width=110,DialogResult=DialogResult.OK,Enabled=false};
                var cancel=new Button{Text="Отмена",Left=304,Top=132,Width=102,DialogResult=DialogResult.Cancel};
                models.SelectedIndexChanged+=delegate{accept.Enabled=models.SelectedIndex>0;};
                dialog.Controls.AddRange(new Control[]{label,models,accept,cancel});
                dialog.AcceptButton=accept;dialog.CancelButton=cancel;
                return dialog.ShowDialog(this)==DialogResult.OK&&models.SelectedIndex>0?(string)models.SelectedItem:null;
            }
        }

        private void PreserveCleanupFailure(Exception error)
        {
            var attempt=cleanupAttempt;if(attempt==null||attempt.DiagnosticSaved)return;
            // This runs before maintenance is released, cancellation unwinds
            // the link, or any recovery can replace the original connection.
            if(serviceTransport!=null&&attempt.ServicePath!=null){
                var response=serviceTransport.Controller.AssetClearLastResponse(attempt.ServicePath,attempt.ServiceConnection);
                if(response!=null)attempt.Response=response;
            }
            var record=new{utc=DateTime.UtcNow.ToString("o"),application=Program.WindowTitle,
                model=attempt.Model,stage=attempt.Stage,resourceSha256=attempt.ResourceSha256,
                expectedJedec=attempt.ExpectedJedec.ToString("X6"),
                sourcePath=attempt.Source==null?null:attempt.Source.Path,
                hub=attempt.Source==null?null:attempt.Source.Hub,port=attempt.Source==null?0:attempt.Source.Port,
                sourceConnection=attempt.Connection,servicePath=attempt.ServicePath,serviceConnection=attempt.ServiceConnection,
                response=attempt.Response==null?null:BitConverter.ToString(attempt.Response),
                originalError=error.ToString(),deviceErrorDetails=attempt.ErrorDetails};
            try{
                string name="kd-full-clean-error-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N")+".json";
                File.WriteAllText(Path.Combine(Program.DataRoot,name),Program.Json.Serialize(record),new UTF8Encoding(false));
                attempt.DiagnosticSaved=true;
            }catch(Exception saveError){
                error.Data["CleanupDiagnosticSaveError"]=saveError.ToString();
            }
        }

        private KdUsbLocation FullCleanEndpoint()
        {
            if(firmwareBoot!=null)
                return firmwareBoot.Error==null?firmwareBoot.Rom:null;
            return firmwareLegacy??firmwareRecoveryRom;
        }

        private static KdFirmwarePlan LoadCleanupPlan(string model)
        {
            if(model!="GMS"&&model!="GAM")throw new InvalidOperationException("Модель KD87A для очистки не выбрана.");
            string resource=model=="GMS"?GmsCleanupResource:CleanupResource;
            string sha256=model=="GMS"?KdFirmwarePlan.GmsCleanupSha256:KdFirmwarePlan.GamCleanupSha256;
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)){
                if(stream==null||stream.Length!=KdFirmwareImage.HeaderBytes+KdFirmwareImage.CodeBytes)
                    throw new InvalidDataException("Служебный образ очистки KD отсутствует или повреждён.");
                var bytes=new byte[(int)stream.Length];
                int offset=0;
                while(offset<bytes.Length){
                    int count=stream.Read(bytes,offset,bytes.Length-offset);
                    if(count==0)throw new EndOfStreamException();
                    offset+=count;
                }
                var image=KdFirmwareImage.Parse(bytes,resource);
                if(!String.Equals(image.Sha256,sha256,StringComparison.Ordinal))
                    throw new InvalidDataException("Контрольная сумма служебного образа очистки KD не совпала.");
                return KdFirmwarePlan.CleanBootstrap(image);
            }
        }

        private async Task BindCleanupRom(KdUsbLocation source,KdBootBinding initialBinding,uint connection)
        {
            if(firmwareBoot!=initialBinding||!KdBootBinding.SameEndpoint(source,FullCleanEndpoint()))
                throw new IOException("USB-подключение KD изменилось после подтверждения.");
            if(!source.Rom&&(serviceTransport==null||serviceTransport.Controller.Connection(source.Path)!=connection))
                throw new IOException("Рабочий сеанс KD изменился после определения модели.");
            if(initialBinding==null){
                if(source.Rom)await RecoverFirmwareBoot();
                else await BootLegacyFirmware(selected:source,selectedConnection:connection);
            }
            if(closing||firmwareBoot==null||firmwareBoot.Error!=null||!source.SamePort(firmwareBoot.Rom))
                throw new IOException(firmwareBoot==null?firmwareMessage:firmwareBoot.Error??"ROM KD на исходном USB-порту не подтверждён.");
        }

        private async Task ReturnCleanupToRom(KdUsbLocation originalPort)
        {
            string path=firmwareUserPath;
            uint connection=firmwareUserConnection;
            var rows=await Task.Run(delegate{return KdFirmwareDiscovery.Capture(firmwareHandles);});
            if(path==null||connection==0||serviceTransport==null||
                !String.Equals(KdBootBinding.SingleUserEndpoint(rows),path,StringComparison.OrdinalIgnoreCase)||
                !serviceTransport.Controller.CleanupRuntimeConfirmed(path,connection))
                throw new IOException("Свежий служебный сеанс KD перед финальным BOOT не подтверждён.");
            foreach(var row in rows){
                if(!row.Legacy||!originalPort.SamePort(row)||
                    !String.Equals(row.Path,path,StringComparison.OrdinalIgnoreCase))continue;
                if(closing||connection==0||serviceTransport.Controller.Connection(path)!=connection)
                    break;
                await BootLegacyFirmware(selected:row,selectedConnection:connection);
                if(!closing&&firmwareBoot!=null&&firmwareBoot.Error==null&&row.SamePort(firmwareBoot.Rom))return;
                throw new IOException(firmwareBoot==null?firmwareMessage:firmwareBoot.Error??"Финальный BOOT не подтверждён.");
            }
            throw new IOException("Подключение служебной KD изменилось перед финальным BOOT.");
        }

        private async Task RunFullCleanFromUi(string selectedModel="Auto")
        {
            if(FirmwareBusy||cleanupPreparing||closing||serviceTransport==null)return;
            var source=FullCleanEndpoint();
            if(source==null)return;
            cleanupPreparing=true;
            var initialBinding=firmwareBoot;
            var originalTransport=serviceTransport;
            uint connection=source.Rom?0:serviceTransport.Controller.Connection(source.Path);
            bool directRom=source.Rom&&(initialBinding==null||initialBinding.Source.Rom);
            cleanupAttempt=new CleanupAttempt{Source=source,Connection=connection};
            try{
                string model=await DetectCleanupModel(source);
                if(closing||FirmwareBusy||serviceTransport!=originalTransport||firmwareBoot!=initialBinding||
                    !KdBootBinding.SameEndpoint(source,FullCleanEndpoint())||
                    (!source.Rom&&serviceTransport.Controller.Connection(source.Path)!=connection))
                    throw new IOException("Подключение KD изменилось во время определения модели. Повторите очистку.");
                if(selectedModel!="Auto"&&selectedModel!="GMS"&&selectedModel!="GAM")
                    throw new InvalidOperationException("Неизвестная модель KD87A.");
                if(model.Length!=0&&selectedModel!="Auto"&&selectedModel!=model)
                    throw new InvalidOperationException("Выбрана модель "+selectedModel+", но подключена KD87A "+model+". Проверьте выбор модели.");
                if(model.Length==0)model=selectedModel=="Auto"?ChooseCleanupModel():selectedModel;
                if(model==null)return;
                cleanupAttempt.Model=model;
                cleanupAttempt.ExpectedJedec=model=="GMS"?KdAssetClearStatus.GmsFullClearJedec:KdAssetClearStatus.FullClearJedec;
                cleanupAttempt.ResourceSha256=model=="GMS"?KdFirmwarePlan.GmsCleanupSha256:KdFirmwarePlan.GamCleanupSha256;
                cleanupAttempt.Stage="Проверка служебного ресурса";
                var bootstrap=LoadCleanupPlan(model);
                await firmwareWorkflow.Run("clean",delegate(string op){
                    bool approved=MessageBox.Show(this,
                        (directRom?"Подтвердите, что в BOOT находится клавиатура KD. Отключите нампад перед очисткой.\r\n\r\n":"")+
                        "Полностью очистить KD87A "+model+"? ПО запустит служебный образ через BOOT. Будут стёрты прошивка, 16 МиБ SPI Flash, вся внутренняя Flash, SRAM и буферы USB и дисплея. После завершения KD останется в BOOT.",
                        "Полностью очистить KD",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
                    return Task.FromResult(approved&&!closing);
                },async delegate(string op){
                    InvalidateInstalledTheme();
                    ObserveInstalledTheme();
                    firmwareUserPath=null;firmwareUserConnection=0;firmwareAfterFullClean=false;
                    serviceTransport.Controller.SetFirmwareMaintenance(true);
                    try{
                        await KdFirmwareWorkflow.FullClean(async delegate{
                            cleanupAttempt.Stage="Вход в BOOT на исходном USB-порту";
                            await BindCleanupRom(source,initialBinding,connection);
                            cleanupAttempt.Stage="Запись и подтверждение служебного образа";
                            await ExecuteRomOperation(bootstrap);
                        },ClearFirmwareExternalMemory,delegate{
                            cleanupAttempt.Stage="Возврат служебного образа в BOOT";
                            return ReturnCleanupToRom(source);
                        },delegate{
                            cleanupAttempt.Stage="Финальное стирание внутренней памяти";
                            return ExecuteRomOperation(KdFirmwarePlan.Clean());
                        });
                        firmwareAfterFullClean=true;
                        firmwareMessage="SPI Flash проверена побайтно. Кадр LCD, SRAM и USB-буфер очищены. ROM подтвердил стирание внутренней Flash. KD остаётся в BOOT.";
                    }catch(Exception ex){PreserveCleanupFailure(ex);throw;}
                    finally{
                        if(serviceTransport!=null)serviceTransport.Controller.SetFirmwareMaintenance(false);
                    }
                });
            }catch(Exception ex){
                PreserveCleanupFailure(ex);
                firmwareOperationFailure="Полная очистка не подтверждена. Этап: "+cleanupAttempt.Stage+". "+ex.Message;
                if(ex.Data.Contains("CleanupDiagnosticSaveError"))firmwareOperationFailure+=" Диагностику не удалось сохранить в Data: "+ex.Data["CleanupDiagnosticSaveError"];
            }
            finally{
                cleanupPreparing=false;
                ObserveInstalledTheme();
                if(firmwareBoot!=null&&firmwareBoot.Error!=null){firmwareBoot=null;FirmwareUsbChanged();}
                if(!firmwareAfterFullClean&&firmwareUserPath!=null&&serviceTransport!=null&&serviceTransport.Controller.Error(firmwareUserPath)!=null)
                    RecoverKdConnection(firmwareUserPath,firmwareUserConnection);
                cleanupAttempt=null;
            }
            await PublishFirmware();
        }
    }
}
