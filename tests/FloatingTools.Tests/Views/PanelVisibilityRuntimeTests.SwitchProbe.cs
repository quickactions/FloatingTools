using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Threading;
using FloatingTools.App.Models;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Tool switching, measured (opt-in: FLOATINGTOOLS_SWITCH_PROBE=1, run alone). A real toolbar,
/// panel and window coordinator (with its settings file) switch between the four tools: the
/// first activation of each tool (its view is created), then repeated switching, timed from the
/// command to the dispatcher going idle (layout done). Memory is read before and after the
/// repeated switching. FLOATINGTOOLS_SWITCH_PROBE_OUT names a file for the table. The probe uses
/// only the harness and commands that existed before this batch, so the same file measures the
/// previous build. Full collections here are the measurement's, never the product's.
/// </summary>
public sealed partial class PanelVisibilityRuntimeTests
{
    [Fact]
    public void SwitchProbe_MeasuresColdAndWarmSwitchingAndMemory()
        => WpfTestApplication.Run(() =>
        {
            if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_SWITCH_PROBE") != "1") return;
            const int warmCycles = 40;
            var table = new StringBuilder();
            using var harness = ShortcutHarness.Create(ToolId.Translation, null);
            DrainDispatcher();

            double Switch(ToolId tool)
            {
                var watch = Stopwatch.StartNew();
                harness.ViewModel.SelectToolCommand.Execute(tool);
                Idle();
                return watch.Elapsed.TotalMilliseconds;
            }

            // Cold: each tool's first activation (Translation is open already).
            table.AppendLine("| measurement | ms |");
            table.AppendLine("|---|---:|");
            foreach (var tool in new[] { ToolId.Notes, ToolId.QuickChat, ToolId.Calendar })
                table.AppendLine($"| first activation: {tool} | {Switch(tool):0.0} |");

            var before = Memory();
            var warm = new List<double>();
            var order = new[] { ToolId.Translation, ToolId.Notes, ToolId.QuickChat, ToolId.Calendar };
            var perTool = order.ToDictionary(tool => tool, _ => new List<double>());
            for (var cycle = 0; cycle < warmCycles; cycle++)
                foreach (var tool in order) { var ms = Switch(tool); warm.Add(ms); perTool[tool].Add(ms); }
            var after = Memory();

            warm.Sort();
            table.AppendLine($"| warm switch, median of {warm.Count} | {warm[warm.Count / 2]:0.00} |");
            table.AppendLine($"| warm switch, 95th percentile | {warm[(int)(warm.Count * 0.95)]:0.00} |");
            table.AppendLine($"| warm switch, max | {warm[^1]:0.00} |");
            foreach (var (tool, times) in perTool)
            {
                times.Sort();
                table.AppendLine($"| warm switch to {tool}: median / 95th percentile | {times[times.Count / 2]:0.0} / {times[(int)(times.Count * 0.95)]:0.0} |");
            }
            table.AppendLine();
            table.AppendLine("| memory | before warm switching | after | change |");
            table.AppendLine("|---|---:|---:|---:|");
            table.AppendLine($"| managed heap MB | {before.Managed:0.0} | {after.Managed:0.0} | {after.Managed - before.Managed:+0.0;-0.0} |");
            table.AppendLine($"| private bytes MB | {before.Private:0.0} | {after.Private:0.0} | {after.Private - before.Private:+0.0;-0.0} |");

            var outPath = Environment.GetEnvironmentVariable("FLOATINGTOOLS_SWITCH_PROBE_OUT");
            if (!string.IsNullOrWhiteSpace(outPath)) File.WriteAllText(outPath, table.ToString());
            Console.WriteLine(table);
        }, TimeSpan.FromMinutes(5));

    private static void Idle()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static (double Managed, double Private) Memory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        using var process = Process.GetCurrentProcess();
        return (GC.GetTotalMemory(forceFullCollection: true) / 1048576.0, process.PrivateMemorySize64 / 1048576.0);
    }
}
