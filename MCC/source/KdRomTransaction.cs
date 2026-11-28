using System;
using System.IO;

namespace MedvedControl.Firmware
{
    internal enum KdRomStep { Version,VersionAck,Erase,EraseAck,BlankSum,BlankSumAck,
        CodeBegin,CodeBeginAck,CodeData,CodeSum,CodeSumAck,MarkerBegin,MarkerBeginAck,
        MarkerData,MarkerSum,MarkerSumAck,FinalVersion,FinalVersionAck,Return,Complete,Failed }
    // Protocol transaction over confirmed ROM reports. No device, sleep, memory
    // model or automatic retransmission. A failed SET may have reached ROM.
    internal sealed class KdRomTransaction
    {
        internal readonly KdFirmwarePlan Plan;
        internal KdRomStep Step {get;private set;}
        internal int Block {get;private set;}
        internal uint Ticket {get;private set;}
        internal string Error {get;private set;}
        internal bool MayHaveChangedFlash {get;private set;}
        internal bool RequiresUserStart {get{return Step==KdRomStep.Complete&&Plan.Image!=null;}}
        private ushort erasedSum,expectedSum,completedRunSum;
        private int codeRun;
        internal int CurrentCodeRunBlocks {get{return Plan.SparseCleanup?Plan.CodeRunBlocks(codeRun):Plan.CodeBlocks;}}
        private uint metadata;
        internal KdRomTransaction(KdFirmwarePlan plan)
        {if(plan==null)throw new ArgumentNullException("plan");Plan=plan;Step=KdRomStep.Version;Ticket=1;}
        internal bool Read {get{return Step==KdRomStep.VersionAck||Step==KdRomStep.EraseAck||
            Step==KdRomStep.BlankSumAck||Step==KdRomStep.CodeBeginAck||Step==KdRomStep.CodeSumAck||
            Step==KdRomStep.MarkerBeginAck||Step==KdRomStep.MarkerSumAck||Step==KdRomStep.FinalVersionAck;}}
        internal bool Finished {get{return Step==KdRomStep.Complete||Step==KdRomStep.Failed;}}
        internal byte[] Report()
        {
            if(Read||Finished)throw new InvalidOperationException("No outgoing report");
            switch(Step){
            case KdRomStep.Version:case KdRomStep.FinalVersion:return KdRomProtocol.Version();
            case KdRomStep.Erase:return Plan.EraseReport();
            case KdRomStep.BlankSum:case KdRomStep.CodeSum:case KdRomStep.MarkerSum:return KdRomProtocol.Checksum();
            case KdRomStep.CodeBegin:return Plan.SparseCleanup?Plan.BeginCodeRun(codeRun):Plan.BeginCode();
            case KdRomStep.CodeData:return Plan.CodeBlock(Block);
            case KdRomStep.MarkerBegin:return Plan.BeginMarker();
            case KdRomStep.MarkerData:return Plan.MarkerBlock();
            case KdRomStep.Return:return KdRomProtocol.ReturnUser();
            default:throw new InvalidOperationException();
            }
        }
        internal void BeforeWrite(uint ticket)
        {
            CheckTicket(ticket,false);
            if(Step==KdRomStep.Erase||Step==KdRomStep.CodeBegin||Step==KdRomStep.CodeData||
                Step==KdRomStep.MarkerBegin||Step==KdRomStep.MarkerData)MayHaveChangedFlash=true;
        }
        internal void Written(uint ticket)
        {
            CheckTicket(ticket,false);
            if(Step==KdRomStep.CodeData){
                Block++;
                int end=Plan.SparseCleanup?Plan.CodeRunStart(codeRun)+Plan.CodeRunBlocks(codeRun):Plan.CodeBlocks;
                if(Block==end)Step=KdRomStep.CodeSum;
            }else if(Step==KdRomStep.MarkerData)Step=KdRomStep.MarkerSum;
            else if(Step==KdRomStep.Return)Step=KdRomStep.Complete;
            else Step++;
            Ticket++;
        }
        internal void Received(uint ticket,byte[] response)
        {
            CheckTicket(ticket,true);
            try{
                switch(Step){
                case KdRomStep.VersionAck:
                    metadata=KdRomProtocol.VersionInfo(response);Step=KdRomStep.Erase;break;
                case KdRomStep.EraseAck:
                    erasedSum=KdRomProtocol.ReadChecksum(response,KdRomProtocol.EraseCommand);
                    if(!Plan.PreservesProfiles&&erasedSum!=0)throw new InvalidDataException("Контрольная сумма после полной очистки не совпала.");
                    Step=KdRomStep.BlankSum;break;
                case KdRomStep.BlankSumAck:
                    if(KdRomProtocol.ReadChecksum(response,KdRomProtocol.ChecksumCommand)!=erasedSum)
                        throw new InvalidDataException("Контрольная сумма после очистки изменилась.");
                    if(Plan.Image==null)Step=KdRomStep.FinalVersion;
                    else{
                        // SUM16: replacing each erased LE16 word (FFFF).
                        uint delta=0;
                        for(int i=0;i<Plan.CodeBlocks;i++){
                            byte[] b=Plan.CodeBlock(i);
                            for(int j=1;j<65;j+=2)delta=unchecked(delta+(uint)(b[j]|b[j+1]<<8)+1u);
                        }
                        expectedSum=unchecked((ushort)(erasedSum+delta));
                        completedRunSum=erasedSum;codeRun=0;
                        Block=Plan.SparseCleanup?Plan.CodeRunStart(codeRun):0;
                        Step=KdRomStep.CodeBegin;
                    }
                    break;
                case KdRomStep.CodeBeginAck:
                    KdRomProtocol.CheckAck(response,KdRomProtocol.ProgramCommand);Step=KdRomStep.CodeData;break;
                case KdRomStep.CodeSumAck:
                    ushort expectedReceipt=expectedSum;
                    if(Plan.SparseCleanup){
                        uint delta=0;
                        int first=Plan.CodeRunStart(codeRun),end=first+Plan.CodeRunBlocks(codeRun);
                        for(int i=first;i<end;i++){
                            byte[] b=Plan.CodeBlock(i);
                            for(int j=1;j<65;j+=2)delta=unchecked(delta+(uint)(b[j]|b[j+1]<<8)+1u);
                        }
                        expectedReceipt=unchecked((ushort)(completedRunSum+delta));
                    }
                    if(KdRomProtocol.ReadChecksum(response,KdRomProtocol.ChecksumCommand)!=expectedReceipt)
                        throw new InvalidDataException("Контрольная сумма записанного кода не совпала. Маркер запуска не записан.");
                    if(Plan.SparseCleanup){
                        completedRunSum=expectedReceipt;
                        if(++codeRun<Plan.CodeRunCount){
                            Block=Plan.CodeRunStart(codeRun);Step=KdRomStep.CodeBegin;break;
                        }
                        if(completedRunSum!=expectedSum)
                            throw new InvalidDataException("Разреженная запись служебного образа не совпала с полной контрольной суммой.");
                    }
                    Step=KdRomStep.MarkerBegin;break;
                case KdRomStep.MarkerBeginAck:
                    KdRomProtocol.CheckAck(response,KdRomProtocol.ProgramCommand);Step=KdRomStep.MarkerData;break;
                case KdRomStep.MarkerSumAck:
                    // FFFF+FFFF -> 5555+AAAA changes SUM16 by +1.
                    if(KdRomProtocol.ReadChecksum(response,KdRomProtocol.ChecksumCommand)!=unchecked((ushort)(expectedSum+1)))
                        throw new InvalidDataException("Контрольная сумма после маркера запуска не совпала.");
                    Step=KdRomStep.FinalVersion;break;
                case KdRomStep.FinalVersionAck:
                    if(KdRomProtocol.VersionInfo(response)!=metadata)throw new InvalidDataException("Метаданные ROM изменились.");
                    Step=Plan.Image==null?KdRomStep.Complete:KdRomStep.Return;break;
                default:throw new InvalidOperationException();
                }
                Ticket++;
            }catch(Exception ex){Fail(ex.Message);throw;}
        }
        private void CheckTicket(uint ticket,bool read)
        {
            if(Finished||ticket!=Ticket||Read!=read)throw new InvalidOperationException("Stale or out-of-order ROM result");
        }
        internal void Fail(string reason)
        {if(Step!=KdRomStep.Complete){Step=KdRomStep.Failed;Error=reason??"Операция прервана.";Ticket++;}}
    }
}
