using System;
using System.Threading.Tasks;

namespace MedvedControl.Firmware
{
    // Serializes the requested operation across asynchronous preparation. No
    // native calls: a refused or failed BOOT never reaches the write delegate.
    internal sealed class KdFirmwareWorkflow
    {
        // Independent user-requested clean path, never called by Program/Update.
        internal static async Task FullClean(Func<Task> prepare,Func<Task> clearAssets,Func<Task> finalBoot,Func<Task> eraseUser)
        {
            if(prepare==null||clearAssets==null||finalBoot==null||eraseUser==null)throw new ArgumentNullException();
            await prepare();await clearAssets();await finalBoot();await eraseUser();
        }
        internal bool Busy {get;private set;}
        internal async Task Run(string operation,Func<string,Task<bool>> prepare,Func<string,Task> execute)
        {
            if(operation!="clean"&&operation!="program"&&operation!="update")throw new ArgumentException("operation");
            if(prepare==null||execute==null)throw new ArgumentNullException();
            if(Busy)return;
            Busy=true;
            try{if(await prepare(operation))await execute(operation);}
            finally{Busy=false;}
        }
    }
}
