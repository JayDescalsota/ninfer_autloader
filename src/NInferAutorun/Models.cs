using System.Text.Json;

namespace NInferAutorun;

public sealed class AppSettings
{
    // Defaults are relative to the app folder (where the exe lives) so a fresh
    // install is portable: <app>\ninfer\...
    public static string DefaultNinferRoot() => Path.Combine(AppContext.BaseDirectory, "ninfer");
    public static string DefaultSaveRunnersFolder() => Path.Combine(DefaultNinferRoot(), "autorun-runners");

    public string NinferRoot { get; set; } = DefaultNinferRoot();
    public string SaveRunnersFolder { get; set; } = DefaultSaveRunnersFolder();
    public int ListenPort { get; set; } = 8081;
    public int InternalPort { get; set; } = 8082;
    public bool BindAllInterfaces { get; set; } = true;
    public int LoadTimeoutSeconds { get; set; } = 180;
    public int ModelSwitchCooldownSeconds { get; set; } = 60; // min seconds between loading different models (0 = off)
    public bool NotifyOnLoad { get; set; } = true;
    public bool CloseHidesToTray { get; set; } = true;
    public string PreloadWireId { get; set; } = "";
}

public sealed class ModelEntry
{
    public string Name { get; set; } = "";
    public string WireId { get; set; } = "";
    public string RunnerPath { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool StandardGenerated { get; set; }
}

public sealed class StoreData
{
    public AppSettings Settings { get; set; } = new();
    public List<ModelEntry> Models { get; set; } = new();
}

public static class Store
{
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NInferAutorun", "settings.json");

    public static StoreData Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var data = JsonSerializer.Deserialize<StoreData>(File.ReadAllText(FilePath));
                if (data != null) return data;
            }
        }
        catch { /* start fresh on corrupt settings */ }
        return new StoreData();
    }

    public static void Save(StoreData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>One standardized runner definition. Generates .bat files in two modes.</summary>
public sealed class RunnerDefinition
{
    public int TemplateVersion { get; set; } = 1;
    public string Name { get; set; } = "";
    public string Mode { get; set; } = "runbat"; // runbat | direct
    public string ModelKey { get; set; } = "";          // run.bat key (runbat mode)
    public string Profile { get; set; } = "tuned";      // run.bat profile arg
    public string ArtifactPath { get; set; } = "";      // .ninfer file (direct mode / info)
    public string DownloadName { get; set; } = "";      // upstream download-model.bat name ("" = not downloadable)
    public string ServerModelId { get; set; } = "";     // --model-id / NINFER_MODEL_ID
    public string Host { get; set; } = "0.0.0.0";
    public int StandalonePort { get; set; } = 8081;
    public int Context { get; set; }               // 0 = unset
    public int FitContext { get; set; }            // 0 = unset
    public int KvCapacity { get; set; }            // direct mode, 0 = same as Context
    public string KvDtype { get; set; } = "";      // "", rk4v4, k8i4, int8, bf16, ...
    public string Spec { get; set; } = "";         // "", mtp, dflash2, none
    public int DraftTokens { get; set; }           // 0 = unset
    public int PrefillChunk { get; set; }          // 0 = unset
    public int Concurrency { get; set; }           // 0 = unset
    public int HostContextMib { get; set; }        // 0 = unset
    public int VramHeadroomMib { get; set; } = -1; // -1 = unset
    public string Vision { get; set; } = "auto";   // auto|on|off
    public string VisionResidency { get; set; } = "";// "", overlay, resident
    public string DraftModelPath { get; set; } = "";
    public string DirectProfile { get; set; } = ""; // direct mode: --profile value ("" = none)
    public string ExtraFlags { get; set; } = "";   // direct mode, verbatim tail
    public List<string> ExtraEnv { get; set; } = new(); // runbat mode, KEY=VALUE lines
    public string SuggestedFileName { get; set; } = "";
    public bool Custom { get; set; } // true = separate user artifact (a local conversion), editable; false = upstream default, locked
    /// <summary>Client-facing model id (wire id) for *this runner preset* — unique per
    /// runner, unlike ServerModelId / ModelKey, which every runner of the same
    /// artifact shares. "" = derive via <see cref="Presets.AliasOf"/> (canonical
    /// id for built-in defaults, name-derived slug for user presets).</summary>
    public string Alias { get; set; } = "";
}

public static class RunnerTemplate
{
    public static string Generate(RunnerDefinition d, string ninferRoot)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("setlocal");
        // Machine-readable definition so Runner Studio can re-import this bat.
        var json = JsonSerializer.Serialize(d);
        foreach (var line in json.Split('\n'))
            sb.AppendLine("rem NRDEF: " + line.TrimEnd('\r'));
        sb.AppendLine($"rem {d.Name} - generated by NInfer Autorun (standard template v{d.TemplateVersion}).");
        sb.AppendLine($"rem Mode: {d.Mode}; context: {(d.Context > 0 ? d.Context.ToString() : "profile default")}; spec: {(string.IsNullOrEmpty(d.Spec) ? "auto" : d.Spec)}; KV: {(string.IsNullOrEmpty(d.KvDtype) ? "auto" : d.KvDtype)}; vision: {d.Vision}.");
        sb.AppendLine("rem The proxy spawns this with NINFER_PORT=<internal> and NINFER_HOST=127.0.0.1; standalone defaults below apply otherwise.");
        sb.AppendLine($"if not defined NINFER_HOST set \"NINFER_HOST={d.Host}\"");
        sb.AppendLine($"if not defined NINFER_PORT set \"NINFER_PORT={d.StandalonePort}\"");
        sb.AppendLine("set \"NINFER_STOP_PORT=%NINFER_PORT%\"");
        sb.AppendLine("if not defined NINFER_STOP_PORT set \"NINFER_STOP_PORT=" + d.StandalonePort + "\"");
        sb.AppendLine("if /i \"%NINFER_PRINT_SETTINGS%\"==\"on\" goto :no_stop");
        sb.AppendLine($"powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"{Path.Combine(ninferRoot, "stop-ninfer-on-port.ps1")}\" -Port %NINFER_STOP_PORT%");
        sb.AppendLine("if errorlevel 1 (");
        sb.AppendLine("  echo Failed to stop the existing NInfer server.");
        sb.AppendLine("  pause");
        sb.AppendLine("  exit /b 1");
        sb.AppendLine(")");
        sb.AppendLine(":no_stop");

        if (d.Mode == "direct")
        {
            sb.AppendLine($"set \"MODEL={d.ArtifactPath}\"");
            sb.AppendLine("if not exist \"%MODEL%\" (");
            sb.AppendLine("  echo Model not found: %MODEL%");
            sb.AppendLine("  pause");
            sb.AppendLine("  exit /b 1");
            sb.AppendLine(")");
            if (!string.IsNullOrWhiteSpace(d.DraftModelPath))
            {
                sb.AppendLine($"set \"DRAFTER={d.DraftModelPath}\"");
                sb.AppendLine("if not exist \"%DRAFTER%\\config.json\" (");
                sb.AppendLine("  echo Drafter not found: %DRAFTER%");
                sb.AppendLine("  pause");
                sb.AppendLine("  exit /b 1");
                sb.AppendLine(")");
            }
            var serve = new List<string>
            {
                $"\"{Path.Combine(ninferRoot, "ninfer-serve.exe")}\" \"%MODEL%\"",
                "--host %NINFER_HOST% --port %NINFER_STOP_PORT%",
            };
            if (!string.IsNullOrWhiteSpace(d.DirectProfile)) serve.Add($"--profile {d.DirectProfile}");
            if (d.Concurrency > 0) serve.Add($"--max-concurrency {d.Concurrency}");
            if (d.Context > 0) serve.Add($"--max-context {d.Context}");
            // Clamp fit floor to context: the server rejects --fit-context > --max-context.
            var fitForServe = d.FitContext > 0 ? d.FitContext : 0;
            if (d.Context > 0 && fitForServe > d.Context) fitForServe = d.Context;
            if (d.KvCapacity > 0) serve.Add($"--kv-capacity {d.KvCapacity}");
            else if (d.Context > 0) serve.Add($"--kv-capacity {d.Context}");
            if (fitForServe > 0) serve.Add($"--fit-context {fitForServe}");
            if (!string.IsNullOrWhiteSpace(d.KvDtype)) serve.Add($"--kv-dtype {d.KvDtype}");
            if (!string.IsNullOrWhiteSpace(d.Spec)) serve.Add($"--spec {d.Spec}");
            if (!string.IsNullOrWhiteSpace(d.DraftModelPath)) serve.Add("--draft-model \"%DRAFTER%\"");
            if (d.DraftTokens > 0) serve.Add($"--draft-tokens {d.DraftTokens}");
            if (d.PrefillChunk > 0) serve.Add($"--prefill-chunk {d.PrefillChunk}");
            if (d.HostContextMib > 0) serve.Add($"--host-context-mib {d.HostContextMib}");
            if (d.Vision == "on") serve.Add("--vision");
            else if (d.Vision == "off") serve.Add("--no-vision");
            if (!string.IsNullOrWhiteSpace(d.VisionResidency)) serve.Add($"--vision-residency {d.VisionResidency}");
            if (!string.IsNullOrWhiteSpace(d.ServerModelId)) serve.Add($"--model-id {d.ServerModelId}");
            if (d.VramHeadroomMib >= 0) serve.Add($"--vram-headroom-mib {d.VramHeadroomMib}");
            if (!string.IsNullOrWhiteSpace(d.ExtraFlags)) serve.Add(d.ExtraFlags.Trim());
            sb.AppendLine("set \"PRINT_ARGS=\"");
            sb.AppendLine("if /i \"%NINFER_PRINT_SETTINGS%\"==\"on\" set \"PRINT_ARGS=--print-settings\"");
            sb.AppendLine(string.Join(" ", serve) + " %PRINT_ARGS%");
            sb.AppendLine("if errorlevel 1 pause");
        }
        else
        {
            // Unset params explicitly clear the variable so a stray NINFER_* in the
            // caller's environment cannot leak into run.bat (it passes any defined var).
            void Env(string name, string val) { sb.AppendLine(string.IsNullOrWhiteSpace(val) ? $"set \"{name}=\"" : $"set \"{name}={val}\""); }
            void EnvN(string name, int val) { sb.AppendLine(val > 0 ? $"set \"{name}={val}\"" : $"set \"{name}=\""); }
            // Unset clears the variable, so a stray NINFER_* in the caller's
            // environment cannot leak into run.bat (it passes any defined var).
            // Note: neither run.bat nor run.sh reads NINFER_FIT_CONTEXT — the
            // fit floor comes from --profile tuned, and only when NINFER_CONTEXT
            // is unset (a pinned context disables the tuned fit). So a runbat
            // preset that wants upstream's auto-fit must leave Context unset;
            // FitContext here only affects direct mode.
            var effectiveFit = d.FitContext > 0 ? d.FitContext : (d.Context > 0 ? d.Context : 0);
            if (d.Context > 0 && effectiveFit > d.Context) effectiveFit = d.Context;
            EnvN("NINFER_CONTEXT", d.Context);
            EnvN("NINFER_FIT_CONTEXT", effectiveFit);
            Env("NINFER_KV_DTYPE", d.KvDtype);
            Env("NINFER_SPEC", d.Spec);
            EnvN("NINFER_DRAFT_TOKENS", d.DraftTokens);
            EnvN("NINFER_PREFILL_CHUNK", d.PrefillChunk);
            EnvN("NINFER_CONCURRENCY", d.Concurrency);
            EnvN("NINFER_HOST_CONTEXT_MIB", d.HostContextMib);
            sb.AppendLine(d.VramHeadroomMib >= 0 ? $"set \"NINFER_VRAM_HEADROOM_MIB={d.VramHeadroomMib}\"" : "set \"NINFER_VRAM_HEADROOM_MIB=\"");
            Env("NINFER_MODEL_ID", d.ServerModelId);
            if (d.Vision == "on") sb.AppendLine("set \"NINFER_VISION=on\"");
            else if (d.Vision == "off") sb.AppendLine("set \"NINFER_VISION=off\"");
            Env("NINFER_VISION_RESIDENCY", d.VisionResidency);
            foreach (var line in d.ExtraEnv)
            {
                var t = line.Trim();
                if (t.Length == 0 || t.StartsWith("#")) continue;
                var eq = t.IndexOf('=');
                if (eq > 0) sb.AppendLine($"set \"{t[..eq].Trim()}={t[(eq + 1)..].Trim()}\"");
            }
            var profileArg = string.IsNullOrWhiteSpace(d.Profile) || d.Profile == "tuned" ? "" : " " + d.Profile;
            sb.AppendLine($"call \"{Path.Combine(ninferRoot, "run.bat")}\" {d.ModelKey}{profileArg}");
            sb.AppendLine("if errorlevel 1 pause");
        }
        return sb.ToString();
    }

    public static RunnerDefinition? TryImport(string batPath)
    {
        try
        {
            var parts = new List<string>();
            foreach (var line in File.ReadLines(batPath))
            {
                var t = line.Trim();
                if (t.StartsWith("rem NRDEF:", StringComparison.OrdinalIgnoreCase))
                    parts.Add(t["rem NRDEF:".Length..].Trim());
            }
            if (parts.Count == 0) return null;
            return JsonSerializer.Deserialize<RunnerDefinition>(string.Concat(parts));
        }
        catch { return null; }
    }

    public static string Slug(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => bad.Contains(c) || c == ' ' ? '-' : c).ToArray()).Trim('-').ToLowerInvariant();
        return s.Length == 0 ? "runner" : s;
    }

    /// <summary>Alias (client model id) derived from a runner name: lowercased,
    /// every run of non-alphanumeric characters collapsed to a single "-".
    /// E.g. "Muse Glimmer 1.5 30B 65K" -> "muse-glimmer-1-5-30b-65k".
    /// Two runners of the same artifact get different aliases because their
    /// names differ, so provider model tables (keyed by id) never collide.</summary>
    public static string AliasSlug(string name)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in (name ?? "").Trim())
        {
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        return sb.ToString().TrimEnd('-');
    }

    /// <summary>Runner file name derived from the runner name: lowercased, with
    /// every run of non-alphanumeric characters collapsed to a single "_",
    /// plus a ".bat" extension. E.g. "Qwen 3.8 27B 262K" -> "qwen_3_8_27b_262k.bat".</summary>
    public static string FileNameFor(string name)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in (name ?? "").Trim())
        {
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            else if (sb.Length > 0 && sb[^1] != '_') sb.Append('_');
        }
        var stem = sb.ToString().TrimEnd('_');
        return (stem.Length == 0 ? "runner" : stem) + ".bat";
    }
}

public static class Presets
{
    public static List<RunnerDefinition> All(string root) => new()
    {
        new RunnerDefinition {
            // Direct mode on purpose: --profile tuned + --prefer spec=mtp is the
            // validated form. run.bat tuned would pick DFlash2 on Windows
            // (188,416 ctx, chunk 4096); MTP tuned is 262,144 on both
            // platforms with chunk 2048 (src/serve/serving_profile.cpp,
            // tests/test_serving_profile.cpp).
            Name = "Qwen 3.8 27B 262K", Mode = "direct", ModelKey = "qwen38-27b",
            ArtifactPath = Path.Combine(root, "models", "qwen3_8_27b.ninfer"),
            ServerModelId = "qwen3.8-27b", DirectProfile = "tuned",
            DownloadName = "qwen38-27b",
            ExtraFlags = "--prefer spec=mtp",
            Context = 262144, PrefillChunk = 2048,
            SuggestedFileName = "run-qwen38-262k.bat",
        },
        new RunnerDefinition {
            // Pure tuned: no Context/FitContext/Concurrency, because
            // NINFER_CONTEXT disables tuned's fit (floor 32,768) and
            // NINFER_FIT_CONTEXT is not read by either launcher. Tuned picks
            // mtp ×3 / 262,144 on Linux, mtp ×2 / 212,992 on Windows,
            // chunk 4096, rk4v4 KV, vision overlay, host cache 8192.
            Name = "Qwen 3.6 35B-A3B (tuned)", Mode = "runbat", ModelKey = "qwen36-35b-a3b",
            ArtifactPath = Path.Combine(root, "models", "qwen3_6_35b_a3b.ninfer"),
            Spec = "mtp",
            DownloadName = "qwen36-35b-a3b",
            SuggestedFileName = "run-qwen36-35b-a3b.bat",
        },
        new RunnerDefinition {
            Name = "Inkling 2 Mini (direct)", Mode = "direct", DownloadName = "inkling2-mini",
            ArtifactPath = Path.Combine(root, "models", "inkling2-mini-q8.ninfer"),
            ServerModelId = "Inkling-2-Mini",
            Context = 110592, KvCapacity = 110592, FitContext = 32768, Spec = "dflash2",
            DraftModelPath = Path.Combine(root, "models", "inkling2-dflash2"),
            PrefillChunk = 4096, Concurrency = 1, HostContextMib = 8192, VramHeadroomMib = 1229,
            Vision = "on", VisionResidency = "overlay",
            SuggestedFileName = "run-inkling2-mini.bat",
        },
        // Remaining upstream download-model models. run.bat keys use the
        // server's --profile tuned defaults (lanes, context, KV, spec, vision
        // are all chosen per model/card by ninfer-serve); direct-only models
        // carry the flags from their model card / download-model.bat.
        new RunnerDefinition {
            // Tuned applies: serving_profile's Qwen27B path covers Qwen3.6-27B
            // too (mtp/dflash2 by artifact, rk4v4, vision overlay, host 8192).
            Name = "Qwen3.6-27B (direct)", Mode = "direct", DownloadName = "qwen36-27b",
            ArtifactPath = Path.Combine(root, "models", "qwen3_6_27b.ninfer"),
            ServerModelId = "qwen3.6-27b", DirectProfile = "tuned",
            SuggestedFileName = "run-qwen36-27b.bat",
        },
        new RunnerDefinition {
            Name = "Qwen3.8-Flash-Next IQ2_XS", Mode = "runbat", ModelKey = "qwen38-flash-next",
            ArtifactPath = Path.Combine(root, "models", "qwen4exp-iq2xs-mtp-vision.ninfer"),
            DownloadName = "qwen38-flash-next",
            SuggestedFileName = "run-qwen38-flash-next.bat",
        },
        new RunnerDefinition {
            Name = "Qwen3.8-Flash-Next UD-IQ3_XXS", Mode = "runbat", ModelKey = "qwen38-flash-next-iq3",
            ArtifactPath = Path.Combine(root, "models", "qwen4exp-ud-iq3xxs-mtp-vision.ninfer"),
            DownloadName = "qwen38-flash-next-iq3",
            SuggestedFileName = "run-qwen38-flash-next-iq3.bat",
        },
        new RunnerDefinition {
            // Pure tuned (NVFP4 path: mtp ×2, 262,144, chunk 2048, rk4v4,
            // no hot-embedding-rows). No pinned Context: that would disable
            // tuned's fit (floor 32,768) for no gain — its ceiling is 262,144
            // on both platforms anyway.
            Name = "Qwen3.8-27B NVFP4 QAD", Mode = "runbat", ModelKey = "qwen38-27b-qad",
            ArtifactPath = Path.Combine(root, "models", "qwen3_8_27b_nvfp4_qad.ninfer"),
            DownloadName = "qwen38-27b-qad",
            SuggestedFileName = "run-qwen38-27b-qad.bat",
        },
        new RunnerDefinition {
            // --profile tuned fills the rest (large-experts path: kv int8,
            // chunk 1024, dflash2 ×7 if the drafter sits beside the model,
            // else mtp ×3, staged rounds, reasoning-loop conclude, sampling).
            // Context/vision/ngram-volume are kept explicit, as run-v100.sh
            // passes them too; tuned still finds the same n-gram volume.
            Name = "Qwen4-35B-A3B Q8_0 (V100)", Mode = "direct", DownloadName = "qwen4-35b-a3b",
            ArtifactPath = Path.Combine(root, "models", "qwen4_35b_a3b_q8_0_vision.ninfer"),
            ServerModelId = "qwen4-35b-a3b", DirectProfile = "tuned",
            Context = 1048576, HostContextMib = 32768, Vision = "on",
            ExtraFlags = $"--ngram-volume \"{Path.Combine(root, "models", "qwen4_35b_a3b_q8_0.ngram")}\"",
            SuggestedFileName = "run-qwen4-35b-a3b-v100.bat",
        },
        new RunnerDefinition {
            Name = "Qwen4-35B-A3B UD-Q4_K_XL", Mode = "direct", DownloadName = "qwen4-35b-a3b-q4-k-xl",
            ArtifactPath = Path.Combine(root, "models", "qwen4-35b-a3b-ud-q4_k_xl-mtp.ninfer"),
            ServerModelId = "qwen4-35b-a3b-q4-k-xl",
            Context = 32768, KvCapacity = 32768, KvDtype = "int8", Spec = "mtp", DraftTokens = 2,
            PrefillChunk = 1024, Concurrency = 1,
            ExtraFlags = "--partial-ram-residency --mtp-joint-acceptance --gdn-async-commit --shared-expert-stream --gdn-head-map --moe-precast-input --prefill-cpu-share 0.4 " +
                         $"--ngram-volume \"{Path.Combine(root, "models", "qwen4-35b-a3b-ud-q4_k_xl-mtp.ninfer.ngram")}\"",
            SuggestedFileName = "run-qwen4-35b-a3b-q4-k-xl.bat",
        },
        // Same card command as UD-Q4_K_XL, except no --moe-precast-input
        // (tuned skips it for iq4_experts builds; the card says so too).
        new RunnerDefinition {
            Name = "Qwen4-35B-A3B UD-IQ4_XS", Mode = "direct", DownloadName = "qwen4-35b-a3b-iq4-xs",
            ArtifactPath = Path.Combine(root, "models", "qwen4-35b-a3b-ud-iq4_xs-mtp.ninfer"),
            ServerModelId = "qwen4-35b-a3b-iq4-xs",
            Context = 32768, KvCapacity = 32768, KvDtype = "int8", Spec = "mtp", DraftTokens = 2,
            PrefillChunk = 1024, Concurrency = 1,
            ExtraFlags = "--partial-ram-residency --mtp-joint-acceptance --gdn-async-commit --shared-expert-stream --gdn-head-map --prefill-cpu-share 0.4 " +
                         $"--ngram-volume \"{Path.Combine(root, "models", "qwen4-35b-a3b-ud-iq4_xs-mtp.ninfer.ngram")}\"",
            SuggestedFileName = "run-qwen4-35b-a3b-iq4-xs.bat",
        },
        new RunnerDefinition {
            // Tuned applies: the artifact is Qwen3_5ForCausalLM with text,
            // vision, mtp and dflash2, so the Qwen27B path picks dflash2 ×7,
            // rk4v4, chunk 4096 (188,416 ceiling on Windows, 262,144 on
            // Linux), vision overlay and host cache 8192 — the card's
            // fastest 3090 serve. A bare launch had none of that.
            Name = "Ternary Bonsai 2.5 27B (direct)", Mode = "direct", DownloadName = "bonsai2-27b",
            ArtifactPath = Path.Combine(root, "models", "bonsai2_5_27b.ninfer"),
            ServerModelId = "bonsai2-27b", DirectProfile = "tuned",
            SuggestedFileName = "run-bonsai2-27b.bat",
        },
        new RunnerDefinition {
            // Pure tuned: ceiling 1,048,576, fit floor 32,768, k8i4 KV,
            // dflash2 15/7 + n-gram copies at one lane, vram-headroom 1024,
            // vision overlay. Pinning Context (the old 52,224) disables
            // tuned's fit entirely, so leave it unset.
            Name = "Muse Glimmer 1.5 30B", Mode = "runbat", ModelKey = "glimmer15",
            ArtifactPath = Path.Combine(root, "models", "glimmer15-vision.ninfer"),
            DownloadName = "glimmer15",
            SuggestedFileName = "run-glimmer15.bat",
        },
        new RunnerDefinition {
            // Same artifact as glimmer15; run.bat adds the uncensored LoRA
            // adapter beside the model (download-model glimmer15-uncensored).
            Name = "Muse Glimmer 1.5 30B (uncensored)", Mode = "runbat", ModelKey = "glimmer15-uncensored",
            ArtifactPath = Path.Combine(root, "models", "glimmer15-vision.ninfer"),
            DownloadName = "glimmer15-uncensored",
            SuggestedFileName = "run-glimmer15-uncensored.bat",
        },
        new RunnerDefinition {
            Name = "NemoChonk-Nano-95B-A7B", Mode = "runbat", ModelKey = "nemochonk",
            ArtifactPath = Path.Combine(root, "models", "nemochonk-mxfp4.ninfer"),
            DownloadName = "nemochonk",
            SuggestedFileName = "run-nemochonk.bat",
        },
    };

    /// Wire id a preset's runner will report (run.bat keys default to artifact ids).
    /// This is the *artifact's* id, shared by every runner preset built on it:
    /// two glimmer15 runners (52K and 65K) both report it.
    public static string WireIdOf(RunnerDefinition d) => d.Mode switch
    {
        _ when !string.IsNullOrWhiteSpace(d.ServerModelId) => d.ServerModelId,
        _ when d.ModelKey == "qwen38-27b" => "qwen3.8-27b",
        _ when d.ModelKey == "qwen36-35b-a3b" => "qwen3.6-35b-a3b",
        _ => d.ModelKey,
    };

    /// <summary>True when <paramref name="d"/> carries a built-in preset's name,
    /// i.e. it is that default preset (not a user variant of it).</summary>
    public static bool IsDefaultPreset(RunnerDefinition d, string root)
        => !string.IsNullOrWhiteSpace(d.Name) &&
           All(root).Any(p => !p.Custom && string.Equals(p.Name, d.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Client-facing model id (alias) for one runner preset. Unique per runner so
    /// a provider's <c>models</c> table (keyed by id, e.g. OpenCode) can list
    /// several runners of the same artifact: built-in defaults keep their
    /// canonical <see cref="WireIdOf"/> (glimmer15, qwen3.8-27b, ...), while a
    /// user preset gets a slug of its runner name ("Muse Glimmer 1.5 30B 65K"
    /// -> muse-glimmer-1-5-30b-65k). An explicit <see cref="RunnerDefinition.Alias"/>
    /// always wins. The proxy routes on the alias, then rewrites the request to
    /// the server-reported id, so the alias need not equal the server's id.
    /// </summary>
    public static string AliasOf(RunnerDefinition d, string root)
    {
        if (!string.IsNullOrWhiteSpace(d.Alias)) return d.Alias.Trim();
        if (IsDefaultPreset(d, root))
        {
            var wire = WireIdOf(d);
            if (!string.IsNullOrWhiteSpace(wire)) return wire;
        }
        var slug = RunnerTemplate.AliasSlug(d.Name);
        if (!string.IsNullOrWhiteSpace(slug)) return slug;
        return WireIdOf(d);
    }

    /// <summary>True when two definitions differ in any field that changes how the runner launches.</summary>
    private static bool LaunchFieldsDiffer(RunnerDefinition a, RunnerDefinition b) =>
        a.Mode != b.Mode || a.ModelKey != b.ModelKey || a.Profile != b.Profile ||
        a.ArtifactPath != b.ArtifactPath || a.DownloadName != b.DownloadName ||
        a.ServerModelId != b.ServerModelId || a.Host != b.Host || a.StandalonePort != b.StandalonePort ||
        a.Context != b.Context || a.FitContext != b.FitContext || a.KvCapacity != b.KvCapacity ||
        a.KvDtype != b.KvDtype || a.Spec != b.Spec || a.DraftTokens != b.DraftTokens ||
        a.PrefillChunk != b.PrefillChunk || a.Concurrency != b.Concurrency ||
        a.HostContextMib != b.HostContextMib || a.VramHeadroomMib != b.VramHeadroomMib ||
        a.Vision != b.Vision || a.VisionResidency != b.VisionResidency ||
        a.DraftModelPath != b.DraftModelPath || a.DirectProfile != b.DirectProfile ||
        a.ExtraFlags != b.ExtraFlags || !a.ExtraEnv.SequenceEqual(b.ExtraEnv);

    /// Generate standardized copies for all presets (missing files only) and
    /// add any missing model entries. Returns generated bat paths.
    public static List<string> EnsureStandardRunners(StoreData store, Action<string> log)
    {
        var root = store.Settings.NinferRoot;
        Directory.CreateDirectory(store.Settings.SaveRunnersFolder);
        var made = new List<string>();
        foreach (var preset in Presets.All(root))
        {
            var bat = Path.Combine(store.Settings.SaveRunnersFolder, preset.SuggestedFileName);
            if (!File.Exists(bat))
            {
                File.WriteAllText(bat, RunnerTemplate.Generate(preset, root));
                made.Add(bat);
                log($"Generated standard runner: {bat}");
            }
            else if (RunnerTemplate.TryImport(bat) is not { } existing || LaunchFieldsDiffer(existing, preset))
            {
                // Stale copy from before a preset changed (e.g. a pinned
                // context that now defers to tuned's auto-fit). Regenerate
                // so the next spawn actually picks up the current preset.
                File.WriteAllText(bat, RunnerTemplate.Generate(preset, root));
                made.Add(bat);
                log($"Regenerated stale standard runner: {bat}");
            }
            // Reconcile by runner file, not just by wire id: a user variant saved
            // before aliases existed may hold this preset's wire id while pointing
            // at its own .bat. Re-alias that row from its definition and still
            // add the default row, so the default is never shadowed/lost.
            var wire = WireIdOf(preset);
            var byPath = store.Models.FirstOrDefault(m => string.Equals(m.RunnerPath, bat, StringComparison.OrdinalIgnoreCase));
            var addDefaultRow = byPath == null;
            if (addDefaultRow)
            {
                var byWire = store.Models.FirstOrDefault(m => string.Equals(m.WireId, wire, StringComparison.OrdinalIgnoreCase));
                if (byWire != null && RunnerTemplate.TryImport(byWire.RunnerPath) is { } heldBy && !IsDefaultPreset(heldBy, root))
                {
                    var alias = AliasOf(heldBy, root);
                    if (!string.IsNullOrWhiteSpace(alias) && !string.Equals(alias, wire, StringComparison.OrdinalIgnoreCase))
                    {
                        byWire.WireId = alias;
                        log($"Re-aliased custom runner '{heldBy.Name}' to '{alias}' (was '{wire}'), freeing the default preset's id.");
                    }
                    else addDefaultRow = false; // held by a default-named definition: treat it as this preset's row
                }
                else if (byWire != null)
                {
                    // Same wire, different file, but the held definition is the
                    // default itself (e.g. moved): point the row at the preset file.
                    byWire.RunnerPath = bat; byWire.Name = preset.Name; byWire.StandardGenerated = true;
                    addDefaultRow = false;
                }
            }
            if (addDefaultRow)
            {
                store.Models.Add(new ModelEntry { Name = preset.Name, WireId = wire, RunnerPath = bat, Enabled = true, StandardGenerated = true });
                log($"Added model mapping: {wire} -> {preset.SuggestedFileName}");
            }
        }
        return made;
    }
}
