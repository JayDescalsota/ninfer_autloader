namespace NInferAutorun;

internal static class Program
{
    // Main must stay synchronous: [STAThread] is ignored on an async entry
    // point, leaving the UI thread MTA so WebView2's CoInitialize(STA) fails
    // with RPC_E_CHANGED_MODE (0x80010106).
    [STAThread]
    private static int Main(string[] args)
    {
        var store = Store.Load();

        // Headless: generate standardized runners from presets and exit.
        if (args.Contains("--generate-runners"))
        {
            var made = Presets.EnsureStandardRunners(store, Console.WriteLine);
            Store.Save(store);
            Console.WriteLine(made.Count == 0 ? "Nothing to generate (already present)." : $"Generated {made.Count} runner(s).");
            return 0;
        }

        // Headless: ensure NInfer is installed (downloads latest release if missing).
        if (args.Contains("--check-ninfer"))
        {
            var ok = Task.Run(() => NinferSetup.EnsureInstalledAsync(store.Settings.NinferRoot, Console.WriteLine, repoUrl: store.Settings.NinferRepoUrl))
                .GetAwaiter().GetResult();
            Console.WriteLine(ok ? "NInfer OK." : "NInfer NOT installed.");
            return ok ? 0 : 1;
        }

        using var mutex = new Mutex(true, "NInferAutorun-SingleInstance", out var createdNew);
        if (!createdNew) return 0; // already running (likely in tray)

        // First run: generate standardized copies of the known runners.
        Presets.EnsureStandardRunners(store, _ => { });
        Store.Save(store);

        ApplicationConfiguration.Initialize();
        var startHidden = args.Contains("--tray") || args.Contains("--hidden");
        Application.Run(new MainForm(store, startHidden));
        return 0;
    }
}
