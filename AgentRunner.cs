using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace WorkList;

public sealed record AgentOutcome(RunStatus Status, string Result, string SessionId, bool ContinuedInFork = false);

public static class AgentRunner
{
    public static async Task<AgentOutcome> ExecuteAsync(ProjectItem project, AgentMember member, string prompt,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var folder = WorkingFolder(project);
        var session = string.Equals(member.SessionFolder, folder, StringComparison.OrdinalIgnoreCase)
            ? member.SessionId : "";
        if (member.Provider == AgentProvider.Codex)
        {
            using var codex = new ProjectCatalog();
            var nativeSession = member.NativeCodexSession ? session : "";
            var inputText = nativeSession.Length > 0 ? prompt : BuildFirstPrompt(project, prompt);
            return await codex.RunCodexAsync(folder, nativeSession, $"{project.Name} · @{member.Name}", inputText, cancellation);
        }

        var start = WorkBuddyStart(folder, session);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 Agent。");
        using var stop = cancellation.Register(() => StopProcess(process));
        var stderr = process.StandardError.ReadToEndAsync();
        var events = new AgentEvents();
        var output = events.Read(process.StandardOutput);
        var input = session.Length > 0 ? prompt : BuildFirstPrompt(project, prompt);
        try
        {
            await process.StandardInput.WriteAsync(input.AsMemory(), cancellation);
            await process.StandardInput.FlushAsync(cancellation);
        }
        catch (IOException)
        {
            // A CLI can reject its options before reading input. Collect its exit result below.
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Drain the terminated process so any partial response is retained.
        }
        finally
        {
            try { process.StandardInput.Close(); }
            catch (IOException) { }
        }

        await process.WaitForExitAsync();
        await output;
        var errors = await stderr;
        if (cancellation.IsCancellationRequested)
            return new(RunStatus.Stopped, events.Result.Length == 0 ? "已停止执行。" : events.Result, events.SessionId);

        if (process.ExitCode == 0 && events.Completed && events.Result.Length > 0)
            return new(RunStatus.Completed, events.Result, events.SessionId);

        var reason = events.Error.Length > 0 ? events.Error :
            errors.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        if (string.IsNullOrWhiteSpace(reason))
            reason = $"Agent 提前退出，退出码 {process.ExitCode}。";
        if (reason.Length > 1500)
            reason = reason[..1500];
        return new(RunStatus.Failed, events.Result.Length == 0 ? reason : events.Result + "\n\n" + reason, events.SessionId);
    }

    private static string BuildFirstPrompt(ProjectItem project, string prompt) =>
        $"项目：{project.Name}\n项目简介：{project.Description}\n\n本次任务：\n{prompt}";

    public static string WorkingFolder(ProjectItem project)
    {
        if (project.Folder.Length > 0)
        {
            if (!Path.IsPathFullyQualified(project.Folder) || !Directory.Exists(project.Folder))
                throw new DirectoryNotFoundException("项目工作目录不可用，请在项目设置中更新。");
            return Path.GetFullPath(project.Folder);
        }

        var folder = Path.Combine(Path.GetDirectoryName(WorkspaceStore.DefaultPath)!, "agent-workspaces", project.Id.ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    public static ProcessStartInfo StartInfo(string executable, string folder, params string[] arguments)
    {
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = encoding,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        return start;
    }

    public static void StopProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    public static string CodexExecutable() => FindExecutable("codex.exe", "Codex") ??
        throw new FileNotFoundException("找不到 Codex CLI。请启动已安装的 Codex，或将 Codex CLI 加入 PATH。");

    private static ProcessStartInfo WorkBuddyStart(string folder, string session)
    {
        var path = FindExecutable("codebuddy.exe");
        ProcessStartInfo start;
        if (path is not null)
        {
            start = StartInfo(path, folder);
        }
        else
        {
            var desktop = FindExecutable("WorkBuddy.exe", "WorkBuddy") ?? InstalledWorkBuddy();
            var localScript = desktop is null ? null : Path.Combine(Path.GetDirectoryName(desktop)!, "resources",
                "app.asar.unpacked", "cli", "dist", "codebuddy.js");
            var npmScript = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm",
                "node_modules", "@tencent-ai", "codebuddy-code", "dist", "codebuddy.js");
            var script = File.Exists(localScript) ? localScript : File.Exists(npmScript) ? npmScript : null;
            var node = FindExecutable("node.exe") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
            if (script is null || !File.Exists(node))
                throw new FileNotFoundException("找不到 WorkBuddy Code CLI。请打开 WorkBuddy 客户端，或安装 WorkBuddy Code CLI 和 Node.js。");
            start = StartInfo(node, folder, script);
        }

        foreach (var argument in new[] { "-p", "--output-format", "stream-json", "--permission-mode", "acceptEdits" })
            start.ArgumentList.Add(argument);
        if (session.Length > 0)
        {
            start.ArgumentList.Add("--resume");
            start.ArgumentList.Add(session);
        }
        return start;
    }

    private static string? FindExecutable(string filename, string? processName = null)
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var cleanDirectory = directory.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(cleanDirectory))
                continue;
            var candidate = Path.Combine(cleanDirectory, filename);
            if (File.Exists(candidate))
                return candidate;
        }

        if (processName is null)
            return null;

        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process)
            {
                try
                {
                    var directory = Path.GetDirectoryName(process.MainModule?.FileName);
                    if (directory is null)
                        continue;
                    foreach (var candidate in new[] { Path.Combine(directory, "resources", filename), Path.Combine(directory, filename) })
                        if (File.Exists(candidate))
                            return candidate;
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
            }
        }
        return null;
    }

    private static string? InstalledWorkBuddy()
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var uninstall = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
            if (uninstall is null)
                continue;
            foreach (var name in uninstall.GetSubKeyNames())
            {
                using var entry = uninstall.OpenSubKey(name);
                if (entry?.GetValue("DisplayName") is not string title || !title.StartsWith("WorkBuddy ", StringComparison.OrdinalIgnoreCase))
                    continue;
                var icon = (entry.GetValue("DisplayIcon") as string)?.Split(',')[0].Trim('"');
                if (icon is not null && Path.IsPathFullyQualified(icon) && File.Exists(icon))
                    return icon;
            }
        }
        return null;
    }

    private sealed class AgentEvents
    {
        public string SessionId { get; private set; } = "";
        public string Result { get; private set; } = "";
        public string Error { get; private set; } = "";
        public bool Completed { get; private set; }

        public async Task Read(StreamReader reader)
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                if (!line.TrimStart().StartsWith('{'))
                    continue;
                try
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;
                    ReadWorkBuddy(root);
                }
                catch (JsonException) { }
            }
        }

        private void ReadWorkBuddy(JsonElement root)
        {
            SetSession(root.String("session_id"));
            if (root.String("type") == "assistant")
            {
                var answer = string.Join("\n", root.Object("message").Elements("content")
                    .Where(part => part.String("type") == "text").Select(part => part.String("text")));
                if (answer.Length > 0)
                    Result = answer;
            }
            if (root.String("type") != "result")
                return;

            Completed = root.Field("is_error").ValueKind == JsonValueKind.False;
            if (root.Elements("permission_denials").Any())
            {
                Completed = false;
                Error = "WorkBuddy 有工具操作需要授权，执行结果可能不完整。";
            }
            if (root.String("result") is { Length: > 0 } result)
            {
                if (root.Field("is_error").ValueKind == JsonValueKind.True)
                    Error = result;
                else
                    Result = result;
            }
        }

        private void SetSession(string candidate)
        {
            if (Guid.TryParse(candidate, out _))
                SessionId = candidate;
        }
    }
}

internal static class JsonFields
{
    public static JsonElement Field(this JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) ? field : default;

    public static JsonElement Object(this JsonElement value, string key) => value.Field(key);

    public static string String(this JsonElement value, string key) => value.Field(key) is { ValueKind: JsonValueKind.String } field
        ? field.GetString() ?? "" : "";

    public static JsonElement.ArrayEnumerator Elements(this JsonElement value, string key) =>
        value.Field(key) is { ValueKind: JsonValueKind.Array } field ? field.EnumerateArray() : default;

    public static long Integer(this JsonElement value, string key) => value.Field(key) is { ValueKind: JsonValueKind.Number } field &&
        field.TryGetInt64(out var number) ? number : 0;
}
