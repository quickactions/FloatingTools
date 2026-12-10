using System.IO;
using System.Net;
using System.Net.Http;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Spending;
using Xunit;

namespace FloatingTools.Tests.Services.Ai;

/// <summary>
/// FloatingTools' side of the real two-process emergency-stop tests. AI Menu's explicit tests
/// (<c>CrossProcessEmergencyStopTests</c> in AiMenu.Tests) start this test run as a separate process with
/// <see cref="RoleVariable"/>, an isolated <c>AI_SPENDING_ROOT</c> under the temporary folder and a
/// signal folder; in a normal run (no role) it does nothing. Fake provider only: nothing is sent anywhere.
/// The request side is wired exactly as App.xaml.cs wires it: the shared-folder watcher calls
/// <see cref="AiClient.StopAll"/> when the other app turns external AI off.
/// </summary>
public sealed class CrossProcessEmergencyStopRole
{
    public const string RoleVariable = "FLOATINGTOOLS_XPROC_ROLE";
    public const string SignalsVariable = "FLOATINGTOOLS_XPROC_SIGNALS";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task PlayTheRoleAiMenuAskedFor()
    {
        var role = Environment.GetEnvironmentVariable(RoleVariable);
        if (string.IsNullOrEmpty(role)) return;

        var root = Environment.GetEnvironmentVariable(AiSpendingFiles.RootVariable);
        var signals = Environment.GetEnvironmentVariable(SignalsVariable);
        Assert.False(string.IsNullOrWhiteSpace(root));
        Assert.False(string.IsNullOrWhiteSpace(signals));
        // Never the owner's real spending folder.
        var temp = Path.GetFullPath(Path.GetTempPath());
        Assert.StartsWith(temp, Path.GetFullPath(root!), StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(temp, Path.GetFullPath(signals!), StringComparison.OrdinalIgnoreCase);

        var ledger = AiSpendingLedger.Open(root!);
        switch (role)
        {
            case "stop":
                ledger.Stop();
                Signal(signals!, "ft-pressed-stop");
                return;
            case "resume":
                ledger.Resume();
                Signal(signals!, "ft-pressed-resume");
                return;
            case "request":
                await RunARequestThatAiMenuStops(ledger, signals!);
                return;
            case "burst":
                await ReserveAtTheSameTimeAsAiMenu(ledger, signals!);
                return;
            case "save-limits":
                await SaveLimitsWhileAiMenuStops(ledger, signals!);
                return;
            case "stop-then-resume":
                // Pressed in quick succession: AI Menu's watcher may never see the stopped state, only
                // the stop generation moving, and must still stop what it is running.
                ledger.Stop();
                ledger.Resume();
                Signal(signals!, "ft-pressed-stop-then-resume");
                return;
            case "unpriced-unwritable":
                await CompleteWithoutCountsWhileNothingCanBeWritten(ledger, signals!);
                return;
            case "hang":
                await HangUntilEnded(ledger, signals!);
                return;
            case "expect-unresolved":
                await ExpectToBeRefusedAsUnresolved(ledger);
                Signal(signals!, "ft-was-refused");
                return;
            default:
                throw new InvalidOperationException("Unknown role " + role);
        }
    }

    private static async Task RunARequestThatAiMenuStops(AiSpendingLedger ledger, string signals)
    {
        var report = new List<string>();
        var calls = 0;
        var answer = false;
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var ai = TestAi.OpenAi(async (_, cancellationToken) =>
        {
            Interlocked.Increment(ref calls);
            if (Volatile.Read(ref answer)) return TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("Resumed."));
            sent.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }, spending: ledger);
        // As App.xaml.cs wires it.
        using var watcher = new AiSpendingWatcher(ledger.Root!, ledger.ReadStopState);
        watcher.StopRequested += (_, _) => ai.Client.StopAll();

        var route = ai.Client.Resolve(AiPurpose.QuickChat);
        var running = ai.Client.CompleteAsync(route, new AiRequest { Prompt = "Synthetic cross-process request" }, CancellationToken.None);
        await sent.Task.WaitAsync(Patience);
        report.Add("in flight at the fake provider");
        Signal(signals, "ft-in-flight");

        // AI Menu presses Stop in its own process; the watcher here cancels the request.
        var stopped = await Assert.ThrowsAsync<AiProviderException>(() => running.WaitAsync(Patience));
        Assert.Equal(AiErrorKind.AiDisabled, stopped.Kind);
        Assert.Contains("may already have processed", stopped.Message, StringComparison.Ordinal);
        var interrupted = Assert.Single(ledger.ReadStatus().Recent);
        Assert.Equal(AiSpendingStates.Unknown, interrupted.State);
        Assert.Equal(AiSpendingApps.FloatingTools, interrupted.App);
        Assert.True(interrupted.ChargedUsd > 0m);
        report.Add($"cancelled: {stopped.Kind}; counted as {interrupted.State} at its full reservation {interrupted.ReservedUsd}");

        // A new request is refused before anything is sent.
        var refused = await Assert.ThrowsAsync<AiProviderException>(() =>
            ai.Client.CompleteAsync(route, new AiRequest { Prompt = "Synthetic request while stopped" }, CancellationToken.None));
        Assert.Equal(AiErrorKind.AiDisabled, refused.Kind);
        Assert.Equal(1, Volatile.Read(ref calls));
        report.Add("new request refused, nothing sent");
        Signal(signals, "ft-refused");

        // AI Menu presses Resume.
        var deadline = DateTime.UtcNow + Patience;
        while (!ledger.ReadStatus(0).Policy.ExternalAiEnabled)
        {
            Assert.True(DateTime.UtcNow < deadline, "AI Menu did not resume.");
            await Task.Delay(100);
        }

        Volatile.Write(ref answer, true);
        var resumed = await ai.Client.CompleteAsync(route, new AiRequest { Prompt = "Synthetic request after resume" }, CancellationToken.None);
        Assert.Equal("Resumed.", resumed.Text);
        Assert.Equal(2, Volatile.Read(ref calls));
        var states = ledger.ReadStatus().Recent.Select(entry => entry.State).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal([AiSpendingStates.Settled, AiSpendingStates.Unknown], states);
        report.Add("after resume a request completed and settled; the interrupted one stays unknown");

        File.WriteAllLines(Path.Combine(signals, "ft-report.txt"), report);
        Signal(signals, "ft-done");
    }

    /// <summary>A request that completes without token counts while AI Menu's test keeps the record from being replaced.</summary>
    private static async Task CompleteWithoutCountsWhileNothingCanBeWritten(AiSpendingLedger ledger, string signals)
    {
        var calls = 0;
        using var ai = TestAi.OpenAi(async (_, cancellationToken) =>
        {
            if (Interlocked.Increment(ref calls) > 1) return TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("Again."));
            Signal(signals, "ft-in-flight");
            await WaitForFile(signals, "answer");
            return TestAi.Json(HttpStatusCode.OK,
                "{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"Hi\"}]}]}");
        }, spending: ledger);
        var route = ai.Client.Resolve(AiPurpose.QuickChat);
        var request = new AiRequest { Prompt = "Synthetic cross-process request" };

        await ai.Client.CompleteAsync(route, request, CancellationToken.None);
        Signal(signals, "ft-completed");
        await WaitForFile(signals, "unblocked");
        var refused = await Assert.ThrowsAsync<AiProviderException>(() => ai.Client.CompleteAsync(route, request, CancellationToken.None));
        Assert.Equal(AiErrorKind.SpendingLimit, refused.Kind);
        Assert.Contains("acknowledge", refused.Message, StringComparison.Ordinal);
        Assert.Equal(1, Volatile.Read(ref calls));
        Signal(signals, "ft-refused");

        await WaitForFile(signals, "acknowledged");
        await ai.Client.CompleteAsync(route, request, CancellationToken.None);
        Assert.Equal(2, Volatile.Read(ref calls));
        Signal(signals, "ft-done");
    }

    /// <summary>A request the provider never answers: AI Menu's test ends this process.</summary>
    private static async Task HangUntilEnded(AiSpendingLedger ledger, string signals)
    {
        using var ai = TestAi.OpenAi(async (_, cancellationToken) =>
        {
            Signal(signals, "ft-in-flight");
            await Task.Delay(TimeSpan.FromMinutes(5), cancellationToken);
            throw new InvalidOperationException("not ended");
        }, spending: ledger);
        await ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.QuickChat), new AiRequest { Prompt = "Synthetic request" }, CancellationToken.None);
    }

    private static async Task ExpectToBeRefusedAsUnresolved(AiSpendingLedger ledger)
    {
        var calls = 0;
        using var ai = TestAi.OpenAi((_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(TestAi.Json(HttpStatusCode.OK, TestAi.OpenAiText("Hi")));
        }, spending: ledger);
        var refused = await Assert.ThrowsAsync<AiProviderException>(() =>
            ai.Client.CompleteAsync(ai.Client.Resolve(AiPurpose.QuickChat), new AiRequest { Prompt = "Synthetic request" }, CancellationToken.None));
        Assert.Equal(AiErrorKind.SpendingLimit, refused.Kind);
        Assert.Contains("acknowledge", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, calls);
    }

    private static async Task WaitForFile(string signals, string name)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!File.Exists(Path.Combine(signals, name)))
        {
            Assert.True(DateTime.UtcNow < deadline, "AI Menu did not signal " + name + ".");
            await Task.Delay(20);
        }
    }

    /// <summary>Reserves 20 requests at once, started together with AI Menu's 20, against one daily limit.</summary>
    private static async Task ReserveAtTheSameTimeAsAiMenu(AiSpendingLedger ledger, string signals)
    {
        Signal(signals, "ft-ready");
        var deadline = DateTime.UtcNow + Patience;
        var go = Path.Combine(signals, "go");
        while (!File.Exists(go))
        {
            Assert.True(DateTime.UtcNow < deadline, "AI Menu did not start the burst.");
            await Task.Delay(5);
        }

        // Both processes start at the same instant, which AI Menu set a moment ahead.
        var start = new DateTime(long.Parse(File.ReadAllText(go), System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);
        while (DateTime.UtcNow < start) Thread.SpinWait(100);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() =>
            ledger.Reserve(new AiSpendingRequest(AiSpendingApps.FloatingTools, "test", AiSpendingProviders.OpenAI, "gpt-6-luna", 10_000, 10_000)))));
        File.WriteAllLines(Path.Combine(signals, "ft-burst.txt"), outcomes.Select(decision => decision.Allowed ? "allowed" : decision.Code ?? "refused"));
        Signal(signals, "ft-done");
    }

    /// <summary>
    /// Saves limits again and again (as Settings → AI spending does) while AI Menu presses Stop in
    /// its own process at the same moment: no save may turn external AI back on.
    /// </summary>
    private static async Task SaveLimitsWhileAiMenuStops(AiSpendingLedger ledger, string signals)
    {
        Signal(signals, "ft-ready");
        var deadline = DateTime.UtcNow + Patience;
        var go = Path.Combine(signals, "go");
        while (!File.Exists(go))
        {
            Assert.True(DateTime.UtcNow < deadline, "AI Menu did not start.");
            await Task.Delay(5);
        }

        var start = new DateTime(long.Parse(File.ReadAllText(go), System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);
        while (DateTime.UtcNow < start) Thread.SpinWait(100);
        var saved = 0;
        for (var round = 0; round < 200; round++)
        {
            try
            {
                ledger.SaveLimits(2.00m + round / 100m, 20.00m, 0.50m);
                saved++;
            }
            catch (IOException)
            {
                // The files were busy for a moment (the other app held the lock): as Settings, try again.
            }
        }

        File.WriteAllText(Path.Combine(signals, "ft-saved.txt"), saved.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Signal(signals, "ft-done");
    }

    private static void Signal(string signals, string name) =>
        File.WriteAllText(Path.Combine(signals, name), DateTimeOffset.UtcNow.ToString("O"));

}
