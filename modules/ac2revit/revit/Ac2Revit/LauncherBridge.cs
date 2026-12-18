using System.IO.Pipes;
using Autodesk.Revit.UI;

namespace Ac2Revit;

// Only a catalogue index crosses the process boundary. Revit owns all paths,
// project choices and transactions, including confirmation for direct writes.
internal sealed class LauncherBridge : IExternalEventHandler
{
    static LauncherBridge? active;
    readonly CancellationTokenSource stop=new();
    readonly object gate=new();
    ExternalEvent? signal;
    TransferAction? pending;
    long expires;

    internal static void Start()
    {
        var bridge=new LauncherBridge();
        bridge.signal=ExternalEvent.Create(bridge);
        active=bridge;
        _=Task.Run(bridge.Listen);
    }
    internal static void Stop()
    {
        if(active is not { } bridge)return;
        active=null;
        bridge.stop.Cancel();
        lock(bridge.gate){bridge.signal?.Dispose();bridge.signal=null;}
    }
    async Task Listen()
    {
        while(!stop.IsCancellationRequested)
        {
            try
            {
                using var channel=new NamedPipeServerStream(TransferAction.Pipe(Environment.ProcessId),
                    PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous);
                await channel.WaitForConnectionAsync(stop.Token);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                timeout.CancelAfter(3000);
                var buffer=new byte[1];
                if(await channel.ReadAsync(buffer,timeout.Token)!=1)continue;
                var action=TransferAction.All.ElementAtOrDefault(buffer[0]);
                buffer[0]=0;
                lock(gate)
                {
                    if(action is {InRevit:true} && pending==null && signal!=null && !stop.IsCancellationRequested)
                    {
                        pending=action;
                        expires=Environment.TickCount64+60000;
                        if(signal.Raise()==ExternalEventRequest.Accepted)buffer[0]=1;
                        else pending=null;
                    }
                }
                await channel.WriteAsync(buffer,timeout.Token);
            }
            catch(OperationCanceledException){}
            catch(Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning("Ac2Revit launcher: "+ex.Message);
                if(!stop.IsCancellationRequested)await Task.Delay(500);
            }
        }
    }
    public string GetName()=>"BotPlus RT — Ac2Revit";
    public void Execute(UIApplication ui)
    {
        TransferAction? item;
        lock(gate)item=pending;
        if(item==null)return;
        try
        {
            if(Environment.TickCount64>expires){TaskDialog.Show(GetName(),"Запрос устарел. Повторите команду.");return;}
            var doc=ui.ActiveUIDocument?.Document;
            if(item.NeedsDocument && (doc==null || doc.IsFamilyDocument))
            {TaskDialog.Show(GetName(),"Откройте проект RVT и повторите команду.");return;}
            if(item.Id is "AcBuildFrame" or "AcEnrich")
            {
                var target=item.Id=="AcBuildFrame"?"Создать новый проект для каркаса?":"Донасытить проект «"+doc!.Title+"»?";
                var prompt=new TaskDialog(GetName()){MainInstruction=target,CommonButtons=TaskDialogCommonButtons.Yes|TaskDialogCommonButtons.Cancel,DefaultButton=TaskDialogResult.Cancel};
                if(prompt.Show()!=TaskDialogResult.Yes)return;
            }
            string message="";
            var result=item.Id switch
            {
                "AcTransfer"=>ExchangeCommands.Export(ui,true,ref message),
                "AcBuildFrame"=>BuildFrameCommand.Run(ui,ref message),
                "AcEnrich"=>EnrichCommand.Run(ui,ref message),
                "AcStructureJoins"=>StructureJoinCommand.Run(ui,ref message),
                "AcBuildLatest"=>BuildLatestCommand.Run(ui,ref message),
                "AcPreview"=>Command.Execute(ui,ref message,true),
                "AcImport"=>Command.Execute(ui,ref message,false),
                _=>Result.Cancelled
            };
            if(result==Result.Failed)TaskDialog.Show(GetName(),message);
        }
        catch(Exception ex){TaskDialog.Show(GetName(),ex.Message);}
        finally{lock(gate)pending=null;}
    }
}
