using System;
using System.Buffers;
using System.Text;
using System.Text.Json;
using UpdateCenter.Models;

namespace UpdateCenter.Services;

// One local review at a time. No settings, model references, log parsing or I/O.
// Only a dedicated user action may supply the selected problem. Never use installation selection.
internal sealed class SoftwareDiagnosticReport
{
    internal const int MaximumBytes = 512;
    internal enum Provider { WinGet = 1 }
    internal enum Source { Unconfirmed = 1, Community }
    internal enum Stage { Discovery = 1, Installation, Verification }
    internal enum Reason { NotManageable = 1, MetadataUnavailable, AmbiguousScope, MultipleCopies,
        ProviderError, InstallerError, PostCheckFailed }
    internal enum PostVerify { NotRun = 1, Unavailable, Failed }
    internal enum Decision { Off, Decline, Cancel, Close, SelectionChanged, Save }

    // Project from structured state only. Unknown provenance means omitting a code.
    // Schema 1 omits package identity and versions until their provenance can be verified.
    internal sealed class Problem
    {
        internal required UpdateKind Kind { get; init; }
        internal required ItemExecutionState State { get; init; }
        internal required ItemTerminalDisposition Disposition { get; init; }
        internal required bool Verified { get; init; }
        internal bool? CanInstall { get; init; }
        internal required string UpdateCenterVersion { get; init; }
        internal required string WinGetVersion { get; init; }
        internal required Provider Provider { get; init; }
        internal required Source Source { get; init; }
        internal required Stage Stage { get; init; }
        internal required Reason Reason { get; init; }
        internal required PostVerify PostVerifyState { get; init; }
        internal uint? WrapperCode { get; init; }
        internal uint? InstallerCode { get; init; }
    }

    internal sealed class Preview(string json)
    {
        internal string Json { get; } = json;
    }

    private readonly object _gate = new();
    private Preview? _active;

    internal Preview? Begin(Problem? selected = null, bool previewRequested = false)
    {
        lock (_gate)
        {
            _active = null;
            if (!previewRequested || selected is null || !Allowed(selected)) return null;
            var bytes = new ArrayBufferWriter<byte>(MaximumBytes);
            using (var json = new Utf8JsonWriter(bytes, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
            {
                json.WriteStartObject();
                json.WriteNumber("schema", 1);
                json.WriteString("updateCenterVersion", selected.UpdateCenterVersion);
                json.WriteString("winGetVersion", selected.WinGetVersion);
                json.WriteString("provider", "WinGet");
                json.WriteString("source", selected.Source.ToString());
                json.WriteString("stage", selected.Stage.ToString());
                json.WriteString("reason", selected.Reason.ToString());
                json.WriteString("postVerifyState", selected.PostVerifyState.ToString());
                if (selected.WrapperCode is uint wrapper) json.WriteNumber("wrapperCode", wrapper);
                if (selected.InstallerCode is uint installer) json.WriteNumber("installerCode", installer);
                json.WriteEndObject();
            }
            if (bytes.WrittenCount > MaximumBytes) return null;
            _active = new Preview(Encoding.UTF8.GetString(bytes.WrittenSpan));
            return _active;
        }
    }

    // Any decision consumes the review. A stale or forged preview never authorizes another payload.
    internal byte[]? Finish(Preview? shown, Decision decision = Decision.Off)
    {
        lock (_gate)
        {
            var current = _active;
            _active = null;
            return decision == Decision.Save && current is not null && ReferenceEquals(shown, current)
                ? Encoding.UTF8.GetBytes(current.Json) : null;
        }
    }

    private static bool Allowed(Problem p)
    {
        if (p.Kind != UpdateKind.Software || p.Verified || p.Provider != Provider.WinGet ||
            p.Source is not (Source.Unconfirmed or Source.Community) ||
            !CanonicalVersion(p.UpdateCenterVersion, client: false) ||
            !CanonicalVersion(p.WinGetVersion, client: true))
            return false;

        if (p.Stage == Stage.Discovery)
            return p.State == ItemExecutionState.Pending && p.Disposition == ItemTerminalDisposition.None &&
                p.CanInstall == false && p.PostVerifyState == PostVerify.NotRun &&
                p.WrapperCode is null && p.InstallerCode is null &&
                p.Reason is Reason.NotManageable or Reason.MetadataUnavailable or Reason.AmbiguousScope or Reason.MultipleCopies;

        if (p.State != ItemExecutionState.Terminal || p.Disposition != ItemTerminalDisposition.Failed ||
            p.CanInstall is not null) return false;
        return p.Stage switch
        {
            Stage.Installation => (p.Reason is Reason.ProviderError or Reason.InstallerError) &&
                (p.PostVerifyState is PostVerify.NotRun or PostVerify.Unavailable or PostVerify.Failed) &&
                p.WrapperCode is not 0 && p.InstallerCode is not 0 &&
                (p.Reason != Reason.ProviderError || p.InstallerCode is null),
            Stage.Verification => p.Reason == Reason.PostCheckFailed && p.PostVerifyState == PostVerify.Failed &&
                (p.WrapperCode is null or 0) && (p.InstallerCode is null or 0),
            _ => false
        };
    }

    // Strict ASCII, canonical decimal components. No coercion, partial parsing or log scanning.
    private static bool CanonicalVersion(string? value, bool client)
    {
        if (value is null || value.Length is < 5 or > 12) return false;
        if (client && value[0] != 'v') return false;
        var text = client ? value.AsSpan(1) : value.AsSpan();
        foreach (var c in text)
            if (c != '.' && !char.IsAsciiDigit(c)) return false;
        if (!Version.TryParse(text, out var version) || !text.SequenceEqual(version.ToString())) return false;
        return version.Major is > 0 and <= 99 && version.Minor <= 99 &&
            version.Build is >= 0 and <= 65535 && version.Revision < 0;
    }
}
