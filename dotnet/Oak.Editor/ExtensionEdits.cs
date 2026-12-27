using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Oak.Application;
using Quercus;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;

internal sealed partial class Workspace
{
    internal bool AllowEdits { get; init; }
    private string? extensionToken;
    private long extensionStarted;
    private bool extensionApproved;
    private Window? editPrompt;
    private readonly Button stopExtensionButton;
    private readonly DispatcherTimer extensionExpiry = new() { Interval = TimeSpan.FromSeconds(60) };

    /// <summary>Expire the extension edit window when its time budget ends.</summary>
    private void ExpireExtension(object? sender, EventArgs args) => EndExtensionEdit(false);

    /// <summary>Release state held for the current extension edit.</summary>
    private void EndExtensionEdit(bool commit)
    {
        if (extensionToken == null) return;
        document.FinishExtensionGroup(commit);
        extensionToken = null;
        extensionExpiry.Stop();
        extensionExpiry.Tick -= ExpireExtension;
        picking = false;
        menu.IsEnabled = shellBody.IsEnabled = true;
        editPrompt?.Close(false);
        stopExtensionButton.IsVisible = false;
        if (!windowClosed)
        {
            status.Text = commit ? Labels.Changed : Labels.Cancelled;
            Refresh();
        }
    }

    /// <summary>Ask for approval before accepting an extension proposal.</summary>
    private async Task<bool> ConfirmExtension(EditProposal plan)
    {
        if (extensionApproved) return true;
        var prompt = new Oak.Views.ExtensionPermissionView { DataContext = new Oak.Views.DialogHeading(Labels.ExtensionEdit) };
        string track = (plan.Media == TrackMedia.Video ? "V" : "A") + (plan.Index + 1);
        string action = plan.Clip == null ? Labels.AiAppend : $"#{plan.Clip} · {Labels.AiCut} {plan.Frame}";
        var allow = ActionButton(Labels.AiApply, () => prompt.Close(true));
        var always = ActionButton(Labels.SessionAllow, () => { extensionApproved = true; prompt.Close(true); });
        var deny = ActionButton(Labels.Deny, () => prompt.Close(false));
        prompt.Message3.Text = $"{plan.Sequence.Name} · {track} · {action}";
        prompt.Message4.Text = ExtensionManifest;
        prompt.Fields.Children.Insert(2, Row(deny, allow, always));
        prompt.Opened += (_, _) => deny.Focus();
        editPrompt = prompt;
        try { return await prompt.ShowDialog<bool>(this); }
        finally { editPrompt = null; }
    }

    /// <summary>Route an extension request and encode its reply.</summary>
    private async Task<string> DispatchExtension(string line)
    {
        var request = JsonNode.Parse(line)!.AsObject();
        string method = request["method"]!.GetValue<string>();
        if (method is not ("edit.begin" or "edit.abort" or "edit.commit" or EditProposal.Add or EditProposal.Split))
            return document.AnswerExtension(line);
        var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request["id"]!.DeepClone() };
        // Attach a structured failure to the original request.
        string Error(int code, string message, string? entity = null)
        {
            reply["error"] = new JsonObject { ["code"] = code, ["message"] = message };
            if (code == -32002) reply["error"]!["data"] = new JsonObject { ["retry_after_ms"] = 500 };
            if (code == -32008) reply["error"]!["data"] = new JsonObject { ["reason"] = message };
            if (entity != null) reply["error"]!["data"] = new JsonObject { ["entity"] = entity };
            return reply.ToJsonString();
        }
        // Return the successful payload under the same request identity.
        string Result(JsonObject value)
        {
            reply["result"] = value;
            return reply.ToJsonString();
        }
        // Use monotonic time for the extension deadline.
        bool Expired() => Stopwatch.GetElapsedTime(extensionStarted) >= TimeSpan.FromSeconds(60);
        if (extensionToken != null && Expired()) EndExtensionEdit(false);
        if (request["params"] is not JsonObject args) return Error(-32602, "Expected object");
        if (method == "edit.begin")
        {
            if (extensionToken != null) return Error(-32002, "Transaction conflict");
            if (args.Count != 1 || args["label"] is not JsonValue v || !v.TryGetValue<string>(out var label) ||
                string.IsNullOrWhiteSpace(label) || label.Length > 128 || label.Any(char.IsControl))
                return Error(-32602, "Expected label");
            if (picking || !IsEnabled || selected == null || proxyCancel != null || exports.Count != 0 ||
                OwnedWindows.Any(w => w.Tag is not Panels) || sequenceViewer.EditingOverlay)
                return Error(-32008, "Editor busy");
            try
            {
                EnsureApplied();
                transport.Stop();
                document.BeginExtensionGroup($"{Path.GetFileName(Path.GetDirectoryName(ExtensionManifest))} · {label}");
            }
            catch (InvalidOperationException) { return Error(-32008, "Editor unavailable"); }
            picking = true;
            menu.IsEnabled = shellBody.IsEnabled = false;
            extensionToken = Guid.NewGuid().ToString("N");
            extensionStarted = Stopwatch.GetTimestamp();
            extensionExpiry.Tick += ExpireExtension;
            extensionExpiry.Start();
            status.Text = Labels.ExtensionEdit;
            stopExtensionButton.IsVisible = true;
            return Result(new JsonObject { ["txn"] = extensionToken });
        }
        if (extensionToken == null || args["txn"] is not JsonValue key ||
            !key.TryGetValue<string>(out var token) || token != extensionToken)
            return Error(-32001, "Invalid transaction");
        args.Remove("txn");
        if (method is "edit.abort" or "edit.commit")
        {
            if (args.Count != 0) return Error(-32602, "Unexpected arguments");
            EndExtensionEdit(method == "edit.commit");
            return Result(new());
        }
        if (selected is not Sequence seq) return Error(-32008, "No active sequence");
        bool split = method == EditProposal.Split;
        if (args[split ? "clip" : "sequence"] is not JsonValue target ||
            !target.TryGetValue<string>(out var entity) || string.IsNullOrWhiteSpace(entity))
            return Error(-32602, "Missing entity id");
        var tracks = document.Tracks(seq.Id);
        if (split)
        {
            if (args.Count != 2 || args["time"] is not JsonObject time || time.Count != 2 ||
                time["num"] is not JsonValue num || !num.TryGetValue<long>(out _) ||
                time["den"] is not JsonValue den || !den.TryGetValue<long>(out var divisor) || divisor <= 0)
                return Error(-32602, "Expected rational time");
            if (!tracks.SelectMany(t => t.Blocks).Any(b => b.IsClip && b.Id.ToString(CultureInfo.InvariantCulture) == entity))
                return Error(-32003, "Unknown clip", entity);
        }
        else if (entity != seq.Id.ToString(CultureInfo.InvariantCulture))
            return Error(-32003, "Unknown active sequence", entity);
        EditProposal plan;
        try { plan = EditProposal.Resolve(seq, tracks, method, args); }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or InvalidOperationException or OverflowException)
        {
            return split ? Error(-32008, "Cut outside editable clip") : Error(-32602, "Invalid or unsupported track");
        }
        bool approved = await ConfirmExtension(plan);
        if (token != extensionToken || Expired())
        {
            EndExtensionEdit(false);
            return Error(-32001, "Expired transaction");
        }
        if (!approved) return Error(-32006, "Confirmation denied");
        try { return Result(document.ExecuteExtensionEdit(plan)); }
        catch (Exception ex) when (ex is InvalidOperationException or EditException or ArgumentException)
        {
            // A native edit may have succeeded before readback failed. Never let
            // the caller commit or retry an operation with an unknown outcome.
            EndExtensionEdit(false);
            return Error(-32008, "Execution failed, transaction rolled back");
        }
    }
}
