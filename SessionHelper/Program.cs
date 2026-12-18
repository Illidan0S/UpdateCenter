using System.IO.Pipes;
using System.Security.Principal;
using UpdateCenter.Contracts;
using UpdateCenter.Core;
using UpdateCenter.Services;

if (args is ["--update-runner-admin" or "--update-runner-user", ..])
    return SessionConsent.RunRunner(args);

const string prefix = "UpdateCenter.Agent.Helper.v1.";
if (args is not ["--pipe", var pipeName] || !pipeName.StartsWith(prefix, StringComparison.Ordinal) ||
    !Guid.TryParseExact(pipeName[prefix.Length..], "N", out _))
{
    Console.Error.WriteLine("Uso: UpdateCenter.SessionHelper --pipe NOME_PIPE");
    return 2;
}

try
{
    var settings = JsonStorage.LoadSettings();
    LocalizationService.Initialize(settings.LanguageMode);
    await using var pipe = new NamedPipeClientStream(
        ".",
        pipeName,
        PipeAccessRights.ReadWrite,
        PipeOptions.Asynchronous,
        TokenImpersonationLevel.Identification,
        HandleInheritability.None);
    using var timeout = new CancellationTokenSource(TimeSpan.FromHours(2));
    await pipe.ConnectAsync(timeout.Token);
    var updates = await SessionUpdateBridge.ReceiveAsync(pipe, timeout.Token);
    if (updates is null) return 0;
    var startedUtc = DateTime.UtcNow;
    var writeGate = new object();
    void Send(SessionHelperResponse response)
    {
        lock (writeGate)
            PipeJsonProtocol.WriteAsync(pipe, response, timeout.Token).GetAwaiter().GetResult();
    }

    var resultStatus = await SessionConsent.RunAsync(
        pipe,
        updates,
        settings,
        progress => Send(new SessionHelperResponse
        {
            IsFinal = false,
            Success = true,
            CurrentIndex = progress.CurrentIndex,
            Total = progress.Total,
            CurrentItemName = progress.CurrentName,
            Message = progress.Message,
            Phase = progress.Phase,
            CurrentItemProgress = progress.CurrentItemProgress,
            RestartRequired = progress.RestartRequired
        }),
        timeout.Token);

    if (resultStatus is null)
    {
        Send(new SessionHelperResponse { IsFinal = true, Success = false, Phase = "consent-cancelled" });
        return 3;
    }

    var remoteResult = new RemoteUpdateResult
    {
        StartedUtc = startedUtc,
        CompletedUtc = DateTime.UtcNow,
        RestartRequired = resultStatus.RestartRequired,
        Results = resultStatus.Results.Select(item => new RemoteUpdateItemResult
        {
            Id = item.Id,
            Name = item.Name,
            Kind = item.Kind,
            Success = item.Success,
            RestartRequired = item.RestartRequired,
            Outcome = item.Outcome,
            Message = item.Message
        }).ToList()
    };
    Send(new SessionHelperResponse
    {
        IsFinal = true,
        Success = true,
        UpdateResult = remoteResult,
        CurrentIndex = resultStatus.Total,
        Total = resultStatus.Total,
        Message = resultStatus.Message,
        CurrentItemProgress = 100,
        RestartRequired = resultStatus.RestartRequired
    });
    return resultStatus.Results.All(x => x.Success) ? 0 : 1;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Operazione locale annullata o scaduta.");
    return 3;
}
catch (Exception ex)
{
    LogService.Write("Session Helper interrotto.", ex);
    Console.Error.WriteLine(ex.Message);
    return 1;
}
