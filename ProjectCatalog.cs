using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WorkList;

public sealed record CatalogProject(string Id, string Name, string Folder, AgentProvider Provider,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public string ExternalId => $"{Provider}:{Id}";
    public string Detail => $"{Provider}  ·  {UpdatedAt.ToLocalTime():yyyy-MM-dd}  ·  {Folder}";
    public override string ToString() => Name;
}

public sealed class ProjectCatalog : IDisposable
{
    private static readonly string WorkBuddyHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".workbuddy");
    private Process? codex;
    private Task<string>? codexErrors;
    private int requestId;
    private string activeThread = "";
    private readonly Dictionary<string, string> workBuddyLogs = new(StringComparer.OrdinalIgnoreCase);

    public async Task<List<CatalogProject>> ListAsync(AgentProvider provider, CancellationToken token)
    {
        if (provider == AgentProvider.WorkBuddy)
            return await Task.Run(ListWorkBuddy, token);

        var results = new List<CatalogProject>();
        foreach (var archived in new[] { false, true })
        {
            string? cursor = null;
            do
            {
                var page = await CodexAsync("thread/list", new { limit = 100, cursor, archived, currentAccountOnly = true,
                    sortKey = "updated_at", sourceKinds = new[] { "cli", "vscode", "appServer" } }, token);
                foreach (var thread in page.Elements("data"))
                {
                    var id = thread.String("id");
                    if (id.Length == 0 || thread.Field("ephemeral").ValueKind == JsonValueKind.True ||
                        thread.String("parentThreadId").Length > 0)
                        continue;
                    var title = thread.String("name");
                    if (title.Length == 0)
                        title = thread.String("preview");

                    results.Add(new(id, ShortTitle(title, "Codex 对话"), thread.String("cwd"), provider,
                        Epoch(thread.Integer("createdAt")), Epoch(thread.Integer("updatedAt"))));
                }
                cursor = Nonempty(page.String("nextCursor"));
            } while (cursor is not null);
        }
        return results.DistinctBy(project => project.ExternalId).OrderByDescending(project => project.UpdatedAt).ToList();
    }

    public async Task<List<ChatEntry>> HistoryAsync(CatalogProject project, CancellationToken token)
    {
        if (project.Provider == AgentProvider.WorkBuddy)
            return await Task.Run(() => ReadWorkBuddyMessages(project, token), token);

        var messages = new List<ChatEntry>();
        string? cursor = null;
        do
        {
            var page = await CodexAsync("thread/turns/list", new { threadId = project.Id, limit = 40, cursor,
                sortDirection = "asc", itemsView = "full" }, token);
            foreach (var turn in page.Elements("data"))
            {
                var started = turn.Integer("startedAt");
                var completed = turn.Integer("completedAt");
                foreach (var item in turn.Elements("items"))
                {
                    var type = item.String("type");
                    if (type == "userMessage")
                        AddMessage(messages, "你", TextParts(item, "content", "text"),
                            started > 0 ? Epoch(started) : project.CreatedAt, true);
                    else if (type == "agentMessage" && item.String("phase") != "commentary")
                        AddMessage(messages, "Codex", item.String("text"),
                            completed > 0 ? Epoch(completed) : started > 0 ? Epoch(started) : project.UpdatedAt, false);
                }
            }
            cursor = Nonempty(page.String("nextCursor"));
        } while (cursor is not null);
        return messages;
    }

    public async Task<AgentOutcome> RunCodexAsync(string folder, string session, string title, string prompt, CancellationToken token)
    {
        var forked = false;
        try
        {
            JsonElement turn;
            try
            {
                turn = session.Length == 0
                    ? await OpenCodexTurn("thread/start", new { cwd = folder, approvalPolicy = "never", sandbox = "workspace-write" }, prompt, token)
                    : await OpenCodexTurn("thread/resume", new { threadId = session, cwd = folder, excludeTurns = true,
                        approvalPolicy = "never", sandbox = "workspace-write" }, prompt, token);
            }
            catch (InvalidDataException error) when (session.Length > 0 &&
                error.Message.Contains("already has an active writer", StringComparison.OrdinalIgnoreCase))
            {
                // This rejection happens before Codex accepts the message, so the new thread receives it only once.
                activeThread = "";
                forked = true;
                turn = await OpenCodexTurn("thread/fork", new { threadId = session, cwd = folder, excludeTurns = true,
                    approvalPolicy = "never", sandbox = "workspace-write" }, prompt, token);
            }
            var turnId = turn.Field("turn").String("id");
            var answer = "";
            while (await ReadResponse(token) is { } response)
            {
                var body = response.Field("params");
                if (body.String("threadId") != activeThread)
                    continue;
                if (response.String("method") == "item/completed" && body.String("turnId") == turnId)
                {
                    var item = body.Field("item");
                    if (item.String("type") == "agentMessage" && item.String("phase") != "commentary")
                        answer = item.String("text");
                }
                if (response.String("method") != "turn/completed" || body.Field("turn").String("id") != turnId)
                    continue;

                var finished = body.Field("turn");
                if (finished.String("status") == "completed")
                {
                    if (session.Length == 0 || forked)
                    {
                        var name = forked ? title + " · 续接" : title;
                        try { await Request("thread/name/set", new { threadId = activeThread, name }, token); }
                        catch (Exception renameError) when (WorkspaceStore.IsDataError(renameError) || renameError is OperationCanceledException)
                        {
                            // The turn already completed. Codex can display the conversation's preview without a custom title.
                        }
                    }
                    return new(RunStatus.Completed, answer.Length > 0 ? answer : "Codex 已完成，完整执行记录可在 Codex 会话中查看。", activeThread, forked);
                }
                var error = finished.Field("error").String("message");
                return new(finished.String("status") == "interrupted" ? RunStatus.Stopped : RunStatus.Failed,
                    error.Length > 0 ? error : "Codex 未完成此轮任务。", activeThread, forked);
            }
            return new(RunStatus.Failed, "Codex 会话已关闭。", activeThread, forked);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new(RunStatus.Stopped, "已停止执行。", activeThread, forked && activeThread.Length > 0);
        }
        catch (Exception error) when (WorkspaceStore.IsDataError(error))
        {
            return new(RunStatus.Failed, error.Message, activeThread, forked && activeThread.Length > 0);
        }
    }

    private async Task<JsonElement> OpenCodexTurn(string method, object parameters, string prompt, CancellationToken token)
    {
        var opened = await CodexAsync(method, parameters, token);
        activeThread = opened.Field("thread").String("id");
        if (!Guid.TryParse(activeThread, out _))
        {
            activeThread = "";
            throw new InvalidDataException("Codex 未返回有效的会话 ID。");
        }
        return await Request("turn/start", new { threadId = activeThread,
            input = new[] { new { type = "text", text = prompt, text_elements = Array.Empty<object>() } } }, token);
    }

    private async Task<JsonElement> CodexAsync(string method, object parameters, CancellationToken token)
    {
        if (codex is null)
        {
            var start = AgentRunner.StartInfo(AgentRunner.CodexExecutable(), Path.GetTempPath(), "app-server", "--listen", "stdio://");
            codex = Process.Start(start) ?? throw new InvalidOperationException("无法读取 Codex 本地对话。");
            codexErrors = codex.StandardError.ReadToEndAsync();
            await Request("initialize", new { clientInfo = new { name = "worklist", title = "工作清单", version = "1.0.0" },
                capabilities = new { experimentalApi = true } }, token);
            await codex.StandardInput.WriteLineAsync("{\"method\":\"initialized\"}".AsMemory(), token);
            await codex.StandardInput.FlushAsync(token);
        }
        return await Request(method, parameters, token);
    }

    private async Task<JsonElement> Request(string method, object parameters, CancellationToken token)
    {
        var id = ++requestId;
        var request = JsonSerializer.Serialize(new { id, method, @params = parameters });
        var process = codex!;
        await process.StandardInput.WriteLineAsync(request.AsMemory(), token);
        await process.StandardInput.FlushAsync(token);
        while (await ReadResponse(token) is { } response)
        {
            if (response.Integer("id") != id)
                continue;
            if (response.Field("error").ValueKind == JsonValueKind.Object)
                throw new InvalidDataException(response.Field("error").String("message"));
            return response.Field("result").Clone();
        }
        var error = (await codexErrors!).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        throw new IOException(error ?? "Codex 对话接口已关闭。");
    }

    private async Task<JsonElement?> ReadResponse(CancellationToken token)
    {
        var line = await codex!.StandardOutput.ReadLineAsync(token);
        if (line is null)
            return null;
        using var document = JsonDocument.Parse(line);
        return document.RootElement.Clone();
    }

    private List<CatalogProject> ListWorkBuddy()
    {
        var path = Path.Combine(WorkBuddyHome, "workbuddy.db");
        if (!File.Exists(path))
            return [];
        workBuddyLogs.Clear();
        var root = Path.Combine(WorkBuddyHome, "projects");
        if (Directory.Exists(root))
        {
            foreach (var file in Directory.EnumerateFiles(root, "*.jsonl", new EnumerationOptions
                { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                workBuddyLogs.TryAdd(Path.GetFileNameWithoutExtension(file), file);
        }

        using var database = new WorkBuddyDatabase(path);
        return database.Projects();
    }

    private List<ChatEntry> ReadWorkBuddyMessages(CatalogProject project, CancellationToken token)
    {
        var messages = new List<ChatEntry>();
        if (!workBuddyLogs.TryGetValue(project.Id, out var path))
            return messages;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var document = JsonDocument.Parse(line);
                var item = document.RootElement;
                var role = item.String("role");
                if (item.String("type") != "message" || item.String("sessionId") != project.Id || role is not ("user" or "assistant"))
                    continue;
                var isUser = role == "user";
                AddMessage(messages, isUser ? "你" : "WorkBuddy", TextParts(item, "content", isUser ? "input_text" : "output_text"),
                    Epoch(item.Integer("timestamp")), isUser);
            }
            catch (JsonException) when (reader.EndOfStream)
            {
                // The desktop client may still be writing the final record.
            }
        }
        return messages;
    }

    private static string TextParts(JsonElement item, string field, string type) =>
        string.Join("\n", item.Elements(field).Where(part => part.String("type") == type).Select(part => part.String("text")));

    private static void AddMessage(List<ChatEntry> messages, string author, string body, DateTimeOffset when, bool user)
    {
        if (!string.IsNullOrWhiteSpace(body))
            messages.Add(new(author, body, when, user));
    }

    private static string? Nonempty(string value) => value.Length == 0 ? null : value;

    private static string ShortTitle(string value, string fallback)
    {
        var firstLine = value.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? fallback;
        return firstLine.Length <= 85 ? firstLine : firstLine[..84] + "…";
    }

    private static DateTimeOffset Epoch(long value) => value > 100_000_000_000
        ? DateTimeOffset.FromUnixTimeMilliseconds(value) : DateTimeOffset.FromUnixTimeSeconds(value);

    public void Dispose()
    {
        if (codex is null)
            return;
        AgentRunner.StopProcess(codex);
        codex.Dispose();
    }

    private sealed class WorkBuddyDatabase : IDisposable
    {
        private readonly IntPtr connection;

        public WorkBuddyDatabase(string path)
        {
            const int readOnly = 1;
            if (Native.Open(path, out connection, readOnly, IntPtr.Zero) != 0)
            {
                Native.Close(connection);
                throw new IOException("无法读取 WorkBuddy 本地项目索引。");
            }
            Native.BusyTimeout(connection, 2000);
        }

        public List<CatalogProject> Projects()
        {
            const string query = """
                SELECT id, coalesce(nullif(custom_title,''),title,''), coalesce(cwd,''), created_at, updated_at
                FROM sessions WHERE deleted_at IS NULL
                ORDER BY updated_at DESC
                """;
            if (Native.Prepare(connection, query, -1, out var statement, IntPtr.Zero) != 0)
                throw new InvalidDataException("当前 WorkBuddy 本地索引格式无法读取。");
            try
            {
                var projects = new List<CatalogProject>();
                int result;
                while ((result = Native.Step(statement)) == 100)
                {
                    var id = Text(statement, 0);
                    if (id.Length > 0)
                        projects.Add(new(id, ShortTitle(Text(statement, 1), "WorkBuddy 对话"), Text(statement, 2), AgentProvider.WorkBuddy,
                            Epoch(Native.Integer(statement, 3)), Epoch(Native.Integer(statement, 4))));
                }
                if (result != 101)
                    throw new IOException("读取 WorkBuddy 本地索引时中断。");
                return projects;
            }
            finally
            {
                Native.Finalize(statement);
            }
        }

        private static string Text(IntPtr statement, int column) => Marshal.PtrToStringUTF8(Native.Text(statement, column)) ?? "";
        public void Dispose() => Native.Close(connection);

        private static class Native
        {
            private const string Library = "winsqlite3.dll";

            [DllImport(Library, EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl)]
            internal static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr connection, int flags, IntPtr vfs);

            [DllImport(Library, EntryPoint = "sqlite3_close", CallingConvention = CallingConvention.Cdecl)]
            internal static extern int Close(IntPtr connection);

            [DllImport(Library, EntryPoint = "sqlite3_busy_timeout", CallingConvention = CallingConvention.Cdecl)]
            internal static extern int BusyTimeout(IntPtr connection, int milliseconds);

            [DllImport(Library, EntryPoint = "sqlite3_prepare_v2", CallingConvention = CallingConvention.Cdecl)]
            internal static extern int Prepare(IntPtr connection, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
                int bytes, out IntPtr statement, IntPtr tail);

            [DllImport(Library, EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.Cdecl)]
            internal static extern int Step(IntPtr statement);

            [DllImport(Library, EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.Cdecl)]
            internal static extern int Finalize(IntPtr statement);

            [DllImport(Library, EntryPoint = "sqlite3_column_text", CallingConvention = CallingConvention.Cdecl)]
            internal static extern IntPtr Text(IntPtr statement, int column);

            [DllImport(Library, EntryPoint = "sqlite3_column_int64", CallingConvention = CallingConvention.Cdecl)]
            internal static extern long Integer(IntPtr statement, int column);
        }
    }
}
