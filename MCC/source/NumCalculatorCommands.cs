using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MedvedControl.Firmware
{
    internal sealed class NumCalculatorCommands : IDisposable
    {
        internal const byte Probe=0, Enable=1, Pass=2, Accept=3, Capture=4, Exit=5, Renew=6;
        internal sealed class Command
        {
            internal byte Action;
            internal uint Sequence;
            internal readonly TaskCompletionSource<NumMacroFrame> Result=
                new TaskCompletionSource<NumMacroFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private readonly Queue<Command> queue=new Queue<Command>();
        private readonly ManualResetEvent available=new ManualResetEvent(false);
        private bool stopped;
        internal volatile bool Enabled;
        internal volatile bool LegacyMuteExit;
        internal WaitHandle Available {get{return available;}}

        internal Task<NumMacroFrame> Send(byte action,uint sequence=0)
        {
            lock(queue){
                var command=new Command{Action=action,Sequence=sequence};
                if(stopped)command.Result.SetCanceled();
                else{queue.Enqueue(command);available.Set();}
                return command.Result.Task;
            }
        }

        internal bool TryTake(out Command command)
        {
            lock(queue){
                command=queue.Count==0?null:queue.Dequeue();
                if(queue.Count==0)available.Reset();
                return command!=null;
            }
        }

        internal void Stop()
        {
            lock(queue){
                if(stopped)return;
                stopped=true;
                Enabled=false;
                while(queue.Count!=0)queue.Dequeue().Result.TrySetCanceled();
            }
        }

        public void Dispose(){Stop();available.Dispose();}
    }
}
