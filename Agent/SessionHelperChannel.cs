using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using UpdateCenter.Contracts;
using UpdateCenter.Core;

namespace UpdateCenter.Agent;

internal static class SessionHelperChannel
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

    internal static async Task ConnectAsync(NamedPipeServerStream pipe, Process helper, CancellationToken token)
    {
        // The ACL admits the interactive user. Only the specific child may send or receive proofs.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        try
        {
            await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid) ||
                pid != helper.Id || helper.HasExited)
                throw new InvalidDataException("Processo Session Helper non riconosciuto.");
        }
        catch
        {
            try { if (!helper.HasExited) helper.Kill(); } catch { }
            throw;
        }
    }

    internal static async Task<ScanResult> ScanAsync(NamedPipeServerStream pipe, Process helper,
        ScanEvidenceStore store, Guid scanId, ApprovalIdentity owner, ScanRequest request, CancellationToken token)
    {
        await ConnectAsync(pipe, helper, token).ConfigureAwait(false);
        await PipeJsonProtocol.WriteAsync(pipe, new SessionHelperRequest
        {
            Command = SessionEvidence.ScanCommand,
            Scan = request
        }, token).ConfigureAwait(false);
        var response = await PipeJsonProtocol.ReadAsync<SessionHelperResponse>(pipe, token).ConfigureAwait(false);
        if (!response.IsFinal || !response.Success || response.ScanResult is null)
            throw new InvalidDataException("Il Session Helper non ha restituito la scansione.");
        var proofs = await PipeJsonProtocol.ReadAsync<Dictionary<string, JsonElement>>(pipe, token).ConfigureAwait(false);
        await helper.WaitForExitAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (helper.ExitCode != 0) throw new InvalidDataException("Session Helper interrotto durante la scansione.");
        store.Remember(scanId, owner, response.ScanResult, proofs);
        return response.ScanResult;
    }

    internal static RemoteUpdateResult ResolveFinal(SessionHelperResponse response, int exitCode,
        IReadOnlyList<RemoteUpdateItem> updates)
    {
        // Only the explicit pre-dispatch refusal from the connected child is cancellation.
        // An EOF, a generic error, or a process exit alone cannot stand in for it.
        if (!response.IsFinal || response.ScanResult is not null)
            throw new InvalidDataException("Risposta finale del Session Helper non valida.");
        if (response.Phase == "consent-cancelled")
        {
            if (!response.Success && response.UpdateResult is null && exitCode == 3)
                throw new OperationCanceledException("Conferma locale annullata.");
            throw new InvalidDataException("Annullamento del Session Helper incoerente.");
        }
        if (!response.Success)
            throw new InvalidDataException(string.IsNullOrWhiteSpace(response.Error)
                ? "Aggiornamento remoto non riuscito."
                : response.Error);
        if (response.UpdateResult is not { Results.Count: > 0 } result || result.Results.Count != updates.Count)
            throw new InvalidDataException("Risultati aggiornamenti remoti mancanti o incompleti.");

        // Software may precede drivers regardless of selection order. Each target
        // must have exactly one result, including unstarted items after revocation.
        var remaining = updates.Select(item => (item.Kind, item.Id)).ToHashSet();
        foreach (var item in result.Results)
            if (item is null || !remaining.Remove((item.Kind, item.Id)) ||
                item.Success && item.Outcome != "Completed")
                throw new InvalidDataException("Risultato remoto incoerente con la selezione.");
        if (exitCode != (result.Results.All(item => item.Success) ? 0 : 1))
            throw new InvalidDataException("Codice di uscita del Session Helper incoerente con i risultati.");
        return result;
    }

    internal static async Task SendUpdatesAsync(NamedPipeServerStream pipe, Process helper,
        ScanEvidenceStore store, Guid scanId, ApprovalIdentity owner, IReadOnlyList<RemoteUpdateItem> updates,
        CancellationToken token)
    {
        await ConnectAsync(pipe, helper, token).ConfigureAwait(false);
        var proofs = store.Take(scanId, owner, updates);
        await PipeJsonProtocol.WriteAsync(pipe, new SessionHelperRequest
        {
            Command = proofs.Count == 0 ? SessionHelperCommands.Install : SessionEvidence.InstallCommand,
            Updates = updates
        }, token).ConfigureAwait(false);
        if (proofs.Count != 0)
            await PipeJsonProtocol.WriteAsync(pipe, proofs, token).ConfigureAwait(false);
    }
}
