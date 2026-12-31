using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NInferAutorun;

/// <summary>One switchable model, as seen by an IDE connector.</summary>
public sealed record ConnectorModel(string DisplayName, string WireId, int ContextTokens, string Source)
{
    public override string ToString() => ContextTokens > 0
        ? $"{DisplayName}  |  model id: {WireId}  |  ctx: {ContextTokens}"
        : $"{DisplayName}  |  model id: {WireId}";
}

public enum ConnectorKind { Json, Yaml, Toml, Gui }

/// <summary>
/// How to point one IDE/app at the NInfer Autorun proxy. File-based connectors
/// generate a snippet and merge it into the IDE's config file (preserving
/// unrelated settings); GUI connectors have no hand-editable model file, so
/// they only show the values to enter.
/// </summary>
public sealed class ConnectorDefinition
{
    public required string Name { get; init; }
    public required ConnectorKind Kind { get; init; }
    /// <summary>Global config file to edit, or null for GUI-only connectors.</summary>
    public string? ConfigPath { get; init; }
    public required string Description { get; init; }
    /// <summary>Short "format" summary shown under the selector.</summary>
    public required string FormatSummary { get; init; }
    public string ProviderId { get; init; } = "ninfer";
    public string ApiKey { get; init; } = "ninfer-autorun";

    /// <summary>Preview snippet: what will be added (file) or the steps (GUI).</summary>
    public required Func<List<ConnectorModel>, string, string, string> Preview { get; init; }
    /// <summary>Merge the models into an existing file's text; returns new text.</summary>
    public required Func<string, List<ConnectorModel>, string, string, string> Write { get; init; }
}

public static class Connectors
{
    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static List<ConnectorDefinition> All() => FileBased().Concat(FileBased2()).Concat(GuiBased()).ToList();

    private static IEnumerable<ConnectorDefinition> FileBased()
    {
        yield return new()
        {
            Name = "OpenCode",
            Kind = ConnectorKind.Json,
            ConfigPath = Path.Combine(Home, ".config", "opencode", "opencode.json"),
            Description = "Terminal agent. Add a provider, then pick 'ninfer/<model>' in the model picker. Model keys must match the proxy's /v1/models ids.",
            FormatSummary = "JSON  |  providers.<id> { package: @opencode/ai/providers/openai-compatible, settings.baseURL, models.<wire-id> }",
            Preview = (models, v1, _) =>
            {
                var prov = new JsonObject
                {
                    ["name"] = "NInfer Autorun",
                    ["package"] = "@opencode/ai/providers/openai-compatible",
                    ["settings"] = new JsonObject { ["baseURL"] = v1, ["apiKey"] = "ninfer-autorun" },
                    ["models"] = new JsonObject(),
                };
                foreach (var m in models)
                {
                    var entry = new JsonObject { ["name"] = m.DisplayName };
                    if (m.ContextTokens > 0)
                        entry["limit"] = new JsonObject { ["context"] = m.ContextTokens, ["output"] = Math.Min(m.ContextTokens / 8, 65536) };
                    prov["models"]![m.WireId] = entry;
                }
                var root = new JsonObject { ["$schema"] = "https://opencode.ai/config.json", ["providers"] = new JsonObject { ["ninfer"] = prov } };
                if (models.Count > 0) root["model"] = $"ninfer/{models[0].WireId}";
                return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            },
            Write = (existing, models, v1, _) =>
            {
                var root = ParseJsonObject(existing);
                var prov = GetOrCreate(GetOrCreate(root, "providers"), "ninfer");
                prov["name"] = "NInfer Autorun";
                prov["package"] = "@opencode/ai/providers/openai-compatible";
                var settings = GetOrCreate(prov, "settings");
                settings["baseURL"] = v1;
                settings["apiKey"] = "ninfer-autorun";
                var mobj = GetOrCreate(prov, "models");
                foreach (var m in models)
                {
                    var entry = new JsonObject { ["name"] = m.DisplayName };
                    if (m.ContextTokens > 0)
                        entry["limit"] = new JsonObject { ["context"] = m.ContextTokens, ["output"] = Math.Min(m.ContextTokens / 8, 65536) };
                    mobj[m.WireId] = entry;
                }
                // Remove legacy v1 shape if present (provider/ninfer with npm/options) to avoid confusion.
                if (root["provider"] is JsonObject legacy && legacy["ninfer"] != null) legacy.Remove("ninfer");
                if (models.Count > 0) root["model"] = $"ninfer/{models[0].WireId}";
                return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            },
        };

        yield return new()
        {
            Name = "Kilo Code (VS Code / CLI)",
            Kind = ConnectorKind.Json,
            ConfigPath = Path.Combine(Home, ".config", "kilo", "kilo.jsonc"),
            Description = "VS Code extension and CLI sharing one config. Custom provider with OpenAI Compatible API; Kilo auto-fetches models from /v1/models.",
            FormatSummary = "JSONC  •  provider.<id> { npm: @ai-sdk/openai-compatible, options.baseURL, models.<wire-id> }",
            Preview = (models, v1, _) => KiloJson(models, v1),
            Write = (existing, models, v1, _) =>
            {
                try
                {
                    var root = ParseJsonObject(existing);
                    var prov = GetOrCreate(GetOrCreate(root, "provider"), "ninfer");
                    prov["npm"] = "@ai-sdk/openai-compatible";
                    prov["name"] = "NInfer Autorun";
                    var options = GetOrCreate(prov, "options");
                    options["baseURL"] = v1;
                    options["apiKey"] = "{env:NINFER_API_KEY}";
                    var mobj = GetOrCreate(prov, "models");
                    foreach (var m in models)
                    {
                        var entry = new JsonObject { ["name"] = m.DisplayName, ["tool_call"] = true };
                        if (m.ContextTokens > 0)
                            entry["limit"] = new JsonObject { ["context"] = m.ContextTokens, ["output"] = Math.Min(m.ContextTokens / 8, 16384) };
                        mobj[m.WireId] = entry;
                    }
                    if (models.Count > 0) root["model"] = $"ninfer/{models[0].WireId}";
                    return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
                }
                catch { return KiloJson(models, v1); } // .jsonc comments/trailing commas: fresh file
            },
        };

        yield return new()
        {
            Name = "Claude Code",
            Kind = ConnectorKind.Json,
            ConfigPath = Path.Combine(Home, ".claude", "settings.json"),
            Description = "Anthropic's terminal agent. Routes via ANTHROPIC_BASE_URL (server root, no /v1 — Claude Code appends /v1/messages). Needs NInfer's Anthropic-compatible endpoint; if /v1/messages fails, put a gateway in front of the proxy.",
            FormatSummary = "JSON  •  env { ANTHROPIC_BASE_URL, ANTHROPIC_AUTH_TOKEN, ANTHROPIC_DEFAULT_*_MODEL }",
            Preview = (models, _, root) =>
            {
                var env = new JsonObject
                {
                    ["ANTHROPIC_BASE_URL"] = root,
                    ["ANTHROPIC_AUTH_TOKEN"] = "ninfer-autorun",
                    ["ANTHROPIC_API_KEY"] = "",
                };
                if (models.Count > 0)
                {
                    env["ANTHROPIC_DEFAULT_OPUS_MODEL"] = models[0].WireId;
                    env["ANTHROPIC_DEFAULT_SONNET_MODEL"] = models[0].WireId;
                    env["ANTHROPIC_DEFAULT_HAIKU_MODEL"] = models[0].WireId;
                    env["ANTHROPIC_MODEL"] = models[0].WireId;
                }
                return new JsonObject { ["env"] = env }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            },
            Write = (existing, models, _, root) =>
            {
                var doc = ParseJsonObject(existing);
                var env = GetOrCreate(doc, "env");
                env["ANTHROPIC_BASE_URL"] = root;
                env["ANTHROPIC_AUTH_TOKEN"] = "ninfer-autorun";
                env["ANTHROPIC_API_KEY"] = "";
                if (models.Count > 0)
                {
                    env["ANTHROPIC_DEFAULT_OPUS_MODEL"] = models[0].WireId;
                    env["ANTHROPIC_DEFAULT_SONNET_MODEL"] = models[0].WireId;
                    env["ANTHROPIC_DEFAULT_HAIKU_MODEL"] = models[0].WireId;
                    env["ANTHROPIC_MODEL"] = models[0].WireId;
                }
                return doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            },
        };
    }
    private static IEnumerable<ConnectorDefinition> FileBased2()
    {
        yield return new()
        {
            Name = "Codex CLI",
            Kind = ConnectorKind.Toml,
            ConfigPath = Path.Combine(Home, ".codex", "config.toml"),
            Description = "OpenAI's terminal agent. Uses the OpenAI Responses API (/v1/responses), which the proxy forwards. Top-level model/model_provider lines stay at the top of the file; the provider table is a marked block at the end.",
            FormatSummary = "TOML  •  model, model_provider, [model_providers.ninfer] { base_url, env_key, wire_api = \"responses\" }",
            Preview = (models, v1, _) => CodexBlock(models, v1),
            Write = (existing, models, v1, _) =>
            {
                var text = SetTomlTopLevel(existing, "model", models.Count > 0 ? models[0].WireId : "");
                text = SetTomlTopLevel(text, "model_provider", "ninfer");
                return ReplaceMarkedBlock(text, CodexBlock(models, v1));
            },
        };

        yield return new()
        {
            Name = "Continue (VS Code)",
            Kind = ConnectorKind.Yaml,
            ConfigPath = Path.Combine(Home, ".continue", "config.yaml"),
            Description = "VS Code assistant. OpenAI-compatible models go under 'models:' with provider: openai and apiBase. Entries are inserted under the existing models: key (or added) inside a marked block.",
            FormatSummary = "YAML  •  models: [ { name, provider: openai, model: <wire-id>, apiBase, roles } ]",
            Preview = (models, v1, _) => ContinueBlock(models, v1),
            Write = (existing, models, v1, _) => InsertIntoYamlModels(existing, ContinueBlock(models, v1)),
        };

        yield return new()
        {
            Name = "Zed",
            Kind = ConnectorKind.Json,
            ConfigPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Zed", "settings.json"),
            Description = "Native editor. The key must NOT go in settings.json — Zed reads it from the system keychain or the NINFER_API_KEY environment variable.",
            FormatSummary = "JSON  •  language_models.openai_compatible.ninfer { api_url, available_models[] }",
            Preview = (models, v1, _) => ZedJson(models, v1),
            Write = (existing, models, v1, _) =>
            {
                var root = ParseJsonObject(existing);
                var prov = GetOrCreate(GetOrCreate(GetOrCreate(root, "language_models"), "openai_compatible"), "ninfer");
                prov["api_url"] = v1;
                var arr = new JsonArray();
                foreach (var m in models)
                    arr.Add(new JsonObject { ["name"] = m.WireId, ["display_name"] = m.DisplayName, ["max_tokens"] = m.ContextTokens > 0 ? m.ContextTokens : 65536 });
                prov["available_models"] = arr;
                return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            },
        };

        yield return new()
        {
            Name = "Aider",
            Kind = ConnectorKind.Yaml,
            ConfigPath = Path.Combine(Home, ".aider.conf.yml"),
            Description = "Terminal pair-programmer. Models are prefixed openai/<wire-id>. Only the first checked model is written (Aider has one main model); use --model openai/<id> to switch.",
            FormatSummary = "YAML  •  model: openai/<wire-id>, openai-api-base, openai-api-key",
            Preview = (models, v1, _) => models.Count == 0
                ? "# Check at least one model."
                : $"model: openai/{models[0].WireId}\nopenai-api-base: {v1}\nopenai-api-key: ninfer-autorun",
            Write = (existing, models, v1, _) =>
            {
                var text = SetYamlTopLevel(existing, "model", models.Count > 0 ? $"openai/{models[0].WireId}" : "");
                text = SetYamlTopLevel(text, "openai-api-base", v1);
                return SetYamlTopLevel(text, "openai-api-key", "ninfer-autorun");
            },
        };

        yield return new()
        {
            Name = "Tabby",
            Kind = ConnectorKind.Toml,
            ConfigPath = Path.Combine(Home, ".tabby", "config.toml"),
            Description = "Self-hosted completion/chat server. Writes only [model.chat.http]; completion/embedding slots need separate FIM/embed models. Restart Tabby after writing.",
            FormatSummary = "TOML  •  [model.chat.http] { kind = \"openai/chat\", model_name, supported_models, api_endpoint, api_key }",
            Preview = (models, v1, _) => TabbyBlock(models, v1),
            Write = (existing, models, v1, _) => ReplaceMarkedBlock(existing, TabbyBlock(models, v1)),
        };
    }

    private static IEnumerable<ConnectorDefinition> GuiBased()
    {
        yield return Gui("Cursor",
            "Settings → Models → API Keys: paste a key (any value), enable Override OpenAI Base URL, then Add Custom Model for each model below.",
            "GUI only  •  Override OpenAI Base URL + Add Custom Model (Settings → Models)\n⚠ Cursor may proxy requests through its own servers, so 127.0.0.1 may not be reachable from there — if models fail, the server is unreachable from Cursor's cloud, not from the proxy.");
        yield return Gui("Cline (VS Code)",
            "Open the Cline panel → gear (⚙) → API Provider: OpenAI Compatible → Base URL, API Key, then pick/type each Model ID. Plan and Act modes may keep separate configs — set both.",
            "GUI only  •  API Provider: OpenAI Compatible → Base URL + API Key + Model ID (settings panel)");
        yield return Gui("Roo Code (VS Code)",
            "Open Roo Code → gear → Providers → + (new profile) → API Provider: OpenAI Compatible → Base URL, API Key, Model ID. Use a separate profile per setup so you don't overwrite others.",
            "GUI only  •  Providers → + → OpenAI Compatible → Base URL + API Key + Model ID");
        yield return Gui("Windsurf / Devin Desktop",
            "BYOK via windsurf.com/subscription/provider-key (or IDE Settings → Models): add an Anthropic API key and pick a BYOK-marked Claude model. Current docs do not offer an arbitrary OpenAI-compatible base URL in Cascade — for a custom endpoint, install Cline, Roo Code or Continue inside Windsurf instead.",
            "GUI only  •  BYOK (Anthropic key, Claude models only in current docs) — no custom base URL field");
    }

    private static ConnectorDefinition Gui(string name, string steps, string format) => new()
    {
        Name = name, Kind = ConnectorKind.Gui, ConfigPath = null,
        Description = steps, FormatSummary = format,
        Preview = (models, v1, _) => models.Count == 0
            ? "Check at least one model."
            : $"Base URL: {v1}\nAPI Key:  ninfer-autorun (any value — the proxy does not authenticate)\n\nModels to add (exact ids):\n" +
              string.Join("\n", models.Select(m => $"  • {m.WireId}  — {m.DisplayName}")) +
              $"\n\nSteps:\n{steps}",
        Write = (_, _, _, _) => "",
    };

    // ---------- discovery: presets (canonical wire id + context) ----------

    /// <summary>
    /// List one entry per runner preset so connectors get the correct alias
    /// (client model id) and context length. A model can have several runners
    /// (e.g. glimmer15 at 52K and at 65K): each gets its own alias, so
    /// provider model tables keyed by id can list them side by side instead
    /// of collapsing onto the shared artifact id. Built-in defaults first,
    /// then saved user presets (NRDEF .bat files), then local .ninfer files
    /// and model-table rows not already covered.
    /// </summary>
    public static List<ConnectorModel> Discover(string ninferRoot, IEnumerable<ModelEntry> storeModels, string? saveRunnersFolder = null)
    {
        var result = new List<ConnectorModel>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var presets = new List<RunnerDefinition>();
        try { presets = Presets.All(ninferRoot); } catch { }

        // Built-in presets first: canonical wire id + context length.
        foreach (var p in presets)
        {
            var wire = Presets.WireIdOf(p);
            if (string.IsNullOrWhiteSpace(wire) || !seen.Add(wire)) continue;
            // Some run.bat/profile-tuned presets leave Context at 0 (server decides).
            // Connectors still need a declared context window; fall back to a sensible default.
            var ctx = p.Context > 0 ? p.Context : (p.KvCapacity > 0 ? p.KvCapacity : 131072);
            result.Add(new ConnectorModel(p.Name, wire, ctx, "preset"));
        }

        // Saved user runner presets: one entry per .bat, keyed by its own
        // alias (stored in NRDEF, or derived from the runner name). Files
        // carrying a built-in preset's name are the defaults above.
        try
        {
            if (!string.IsNullOrWhiteSpace(saveRunnersFolder) && Directory.Exists(saveRunnersFolder))
                foreach (var bat in Directory.EnumerateFiles(saveRunnersFolder, "*.bat").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    if (RunnerTemplate.TryImport(bat) is not { } def || string.IsNullOrWhiteSpace(def.Name)) continue;
                    seenPaths.Add(bat);
                    if (presets.Any(p => string.Equals(p.Name, def.Name, StringComparison.OrdinalIgnoreCase))) continue;
                    var alias = Presets.AliasOf(def, ninferRoot);
                    if (string.IsNullOrWhiteSpace(alias) || !seen.Add(alias)) continue;
                    var ctx = def.Context > 0 ? def.Context : (def.KvCapacity > 0 ? def.KvCapacity : 0);
                    result.Add(new ConnectorModel(def.Name, alias, ctx, "runner"));
                }
        }
        catch { }

        // Also surface any custom/local .ninfer not covered by a preset (context unknown).
        try
        {
            var dir = Path.Combine(ninferRoot, "models");
            if (Directory.Exists(dir))
                foreach (var file in Directory.EnumerateFiles(dir, "*.ninfer").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    if (presets.Any(p => string.Equals(Path.GetFileName(p.ArtifactPath), Path.GetFileName(file), StringComparison.OrdinalIgnoreCase))) continue;
                    var stem = Path.GetFileNameWithoutExtension(file);
                    if (seen.Add(stem)) result.Add(new ConnectorModel(Humanize(stem), stem, 0, "models folder"));
                }
        }
        catch { }

        // Then any enabled DB entries not already covered (custom wire ids).
        // Skip rows whose runner file was already listed as a "runner" above —
        // its alias (with context) is authoritative over the row's wire id.
        foreach (var m in storeModels.Where(m => m.Enabled && !string.IsNullOrWhiteSpace(m.WireId)))
        {
            if (!string.IsNullOrWhiteSpace(m.RunnerPath) && seenPaths.Contains(m.RunnerPath)) continue;
            var wire = m.WireId.Trim();
            if (!seen.Add(wire)) continue;
            var name = string.IsNullOrWhiteSpace(m.Name) ? wire : m.Name;
            result.Add(new ConnectorModel(name, wire, 0, "model table"));
        }
        return result;
    }

    private static string Humanize(string stem)
        => string.Join(' ', stem.Split(new[] { '_', '-', '.' }, StringSplitOptions.RemoveEmptyEntries));

    // ---------- snippet builders ----------

    private static string KiloJson(List<ConnectorModel> models, string v1)
    {
        var prov = new JsonObject
        {
            ["npm"] = "@ai-sdk/openai-compatible",
            ["name"] = "NInfer Autorun",
            ["options"] = new JsonObject { ["baseURL"] = v1, ["apiKey"] = "{env:NINFER_API_KEY}" },
            ["models"] = new JsonObject(),
        };
        foreach (var m in models)
        {
            var entry = new JsonObject { ["name"] = m.DisplayName, ["tool_call"] = true };
            if (m.ContextTokens > 0)
                entry["limit"] = new JsonObject { ["context"] = m.ContextTokens, ["output"] = Math.Min(m.ContextTokens / 8, 16384) };
            prov["models"]![m.WireId] = entry;
        }
        var root = new JsonObject { ["$schema"] = "https://app.kilo.ai/config.json", ["provider"] = new JsonObject { ["ninfer"] = prov } };
        if (models.Count > 0) root["model"] = $"ninfer/{models[0].WireId}";
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static string ZedJson(List<ConnectorModel> models, string v1)
    {
        var arr = new JsonArray();
        foreach (var m in models)
            arr.Add(new JsonObject { ["name"] = m.WireId, ["display_name"] = m.DisplayName, ["max_tokens"] = m.ContextTokens > 0 ? m.ContextTokens : 65536 });
        return new JsonObject
        {
            ["language_models"] = new JsonObject
            {
                ["openai_compatible"] = new JsonObject
                {
                    ["ninfer"] = new JsonObject { ["api_url"] = v1, ["available_models"] = arr },
                },
            },
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static string CodexBlock(List<ConnectorModel> models, string v1) =>
        "# BEGIN NInfer Autorun (Connectors tab)\n" +
        "[model_providers.ninfer]\n" +
        "name = \"NInfer Autorun\"\n" +
        $"base_url = \"{v1}\"\n" +
        "env_key = \"NINFER_API_KEY\"\n" +
        "wire_api = \"responses\"\n" +
        "requires_openai_auth = false\n" +
        "# END NInfer Autorun" +
        (models.Count > 0 ? $"\n\n# Default model is set at the top of this file: {models[0].WireId}" : "");

    private static string TabbyBlock(List<ConnectorModel> models, string v1)
    {
        var first = models.FirstOrDefault()?.WireId ?? "";
        var supported = string.Join(", ", models.Select(m => "\"" + m.WireId + "\""));
        return "# BEGIN NInfer Autorun (Connectors tab)\n" +
               "[model.chat.http]\n" +
               "kind = \"openai/chat\"\n" +
               "model_name = \"" + first + "\"\n" +
               "supported_models = [ " + supported + " ]\n" +
               "api_endpoint = \"" + v1 + "\"\n" +
               "api_key = \"ninfer-autorun\"\n" +
               "# END NInfer Autorun";
    }

    private static string ContinueBlock(List<ConnectorModel> models, string v1)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("# BEGIN NInfer Autorun (Connectors tab)");
        foreach (var m in models)
        {
            sb.AppendLine($"  - name: {YamlQuote(m.DisplayName)}");
            sb.AppendLine("    provider: openai");
            sb.AppendLine($"    model: {YamlQuote(m.WireId)}");
            sb.AppendLine($"    apiBase: {v1}");
            sb.AppendLine("    apiKey: ninfer-autorun");
            sb.AppendLine("    capabilities:");
            sb.AppendLine("      - tool_use");
            sb.AppendLine("    roles:");
            sb.AppendLine("      - chat");
            sb.AppendLine("      - edit");
            sb.AppendLine("      - apply");
            if (m.ContextTokens > 0)
            {
                sb.AppendLine("    defaultCompletionOptions:");
                sb.AppendLine($"      contextLength: {m.ContextTokens}");
            }
        }
        sb.Append("# END NInfer Autorun");
        return sb.ToString();
    }

    // ---------- generic merge helpers ----------

    private static JsonObject ParseJsonObject(string existing)
    {
        if (string.IsNullOrWhiteSpace(existing)) return new JsonObject();
        try
        {
            var node = JsonNode.Parse(existing, new JsonNodeOptions(), new JsonDocumentOptions { AllowTrailingCommas = true });
            if (node is JsonObject obj) return obj;
        }
        catch { /* corrupt / JSONC: start fresh */ }
        return new JsonObject();
    }

    private static JsonObject GetOrCreate(JsonObject parent, string key)
    {
        if (parent[key] is not JsonObject child) { child = new JsonObject(); parent[key] = child; }
        return child;
    }

    private static string ReplaceMarkedBlock(string existing, string block)
    {
        var lines = existing.Replace("\r\n", "\n").Split('\n').ToList();
        int begin = lines.FindIndex(l => l.TrimStart().StartsWith("# BEGIN NInfer Autorun"));
        int end = lines.FindIndex(l => l.TrimStart().StartsWith("# END NInfer Autorun"));
        if (begin >= 0 && end >= begin)
            lines.RemoveRange(begin, end - begin + 1);
        var text = string.Join("\n", lines).TrimEnd();
        return text.Length == 0 ? block : text + "\n\n" + block;
    }

    /// <summary>Set a top-level TOML key, keeping it before the first [table].</summary>
    private static string SetTomlTopLevel(string text, string key, string value)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        int firstTable = lines.FindIndex(l => l.TrimStart().StartsWith('['));
        int existing = lines.FindIndex(l => Regex.IsMatch(l, $"^\\s*{Regex.Escape(key)}\\s*="));
        var replacement = value.Length == 0 ? "" : $"{key} = \"{value}\"";
        if (existing >= 0) lines[existing] = replacement;
        else lines.Insert(firstTable < 0 ? lines.Count : firstTable, replacement);
        return string.Join("\n", lines).TrimEnd();
    }

    /// <summary>Set a top-level YAML key (insert at top when absent).</summary>
    private static string SetYamlTopLevel(string text, string key, string value)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        int existing = lines.FindIndex(l => Regex.IsMatch(l, $"^{Regex.Escape(key)}\\s*:"));
        if (existing >= 0) lines[existing] = $"{key}: {value}";
        else lines.Insert(0, $"{key}: {value}");
        return string.Join("\n", lines).TrimEnd();
    }

    /// <summary>Insert a marked YAML block under an existing 'models:' key, else append one.</summary>
    private static string InsertIntoYamlModels(string existing, string block)
    {
        var lines = existing.Replace("\r\n", "\n").Split('\n').ToList();
        int begin = lines.FindIndex(l => l.TrimStart().StartsWith("# BEGIN NInfer Autorun"));
        int end = lines.FindIndex(l => l.TrimStart().StartsWith("# END NInfer Autorun"));
        if (begin >= 0 && end >= begin) lines.RemoveRange(begin, end - begin + 1);
        var blockLines = block.Replace("\r\n", "\n").Split('\n');
        int modelsIdx = lines.FindIndex(l => Regex.IsMatch(l, "^models:\\s*$"));
        if (modelsIdx < 0)
        {
            var text = string.Join("\n", lines).TrimEnd();
            return (text.Length == 0 ? "" : text + "\n\n") + "models:\n" + string.Join("\n", blockLines);
        }
        lines.InsertRange(modelsIdx + 1, blockLines);
        return string.Join("\n", lines).TrimEnd();
    }

    private static string YamlQuote(string s)
    {
        bool quote = s.Length == 0 || s.Trim() != s || s.Any(c => ":#{}[],&*?|-<>!%@`\"'".Contains(c));
        if (!quote) return s;
        var sb = new System.Text.StringBuilder("\"");
        foreach (var ch in s)
        {
            if (ch == '\\' || ch == '"') sb.Append('\\');
            sb.Append(ch);
        }
        sb.Append('"');
        return sb.ToString();
    }
}
