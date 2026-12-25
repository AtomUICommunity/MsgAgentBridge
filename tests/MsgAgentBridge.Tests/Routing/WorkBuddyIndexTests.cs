using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MsgAgentBridge.Presentation.ViewModels;
using MsgAgentBridge.Routing.Models;
using MsgAgentBridge.Tests.Presentation;
using MsgAgentBridge.WorkBuddy.Services;
using Xunit;

namespace MsgAgentBridge.Tests.Routing;

/// <summary>使用隔离的 WAL 数据库和合成 CLI 验证新建、备份、重新发现与失败边界。</summary>
public sealed class WorkBuddyIndexTests
{
    /// <summary>创建简化的本机索引。保持连接打开，确保备份测试包含尚未检查点的 WAL 数据。</summary>
    private static SqliteConnection Seed(string root)
    {
        string id = Guid.NewGuid().ToString();
        string directory = Directory.CreateDirectory(Path.Join(root, "projects", "demo")).FullName;
        File.WriteAllText(Path.Join(directory, id + ".jsonl"),
            JsonSerializer.Serialize(new { sessionId = id, cwd = root, aiTitle = "原记录" }));
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Join(root, "workbuddy.db"), Pooling = false
        }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE spaces(id TEXT PRIMARY KEY,user_id TEXT,transport TEXT,status TEXT,deleted_at INTEGER);
            CREATE TABLE sessions(id TEXT PRIMARY KEY,cwd TEXT,user_id TEXT,title TEXT,custom_title TEXT,
                status TEXT,created_at INTEGER,updated_at INTEGER,last_activity_at INTEGER,source_mode TEXT,
                mode TEXT,transport TEXT,space_id TEXT,deleted_at INTEGER,is_background_automation INTEGER);
            INSERT INTO spaces VALUES('group','PRIVATE','local','active',-1);
            INSERT INTO sessions(id,cwd,user_id,title,status,transport,space_id)
                VALUES($id,$cwd,'PRIVATE','原记录','completed','local','group');
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$cwd", root);
        command.ExecuteNonQuery();
        return db;
    }

    /// <summary>仅通过静态测试 SQL 读取标量，文件路径通过参数传递。</summary>
    private static object? Query(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    /// <summary>同一账号、唯一工作目录匹配才可登记。验证原行、备份内容、重复标识和多账号保护。</summary>
    [Fact]
    public void RegistrationIsInsertOnlyAndBackedUp()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var db = Seed(dir.FullName);
            var index = new WorkBuddyIndex(db.DataSource, dir.FullName, "PRIVATE");
            Assert.True(index.Available("PRIVATE"));
            Assert.False(index.Available("OTHER"));
            var id = Guid.NewGuid().ToString();
            var project = new Project("demo", dir.FullName);
            Assert.Throws<InvalidDataException>(() => index.Register(id, project, "OTHER"));
            index.Register(id, project, "PRIVATE");
            Assert.Equal(2L, Query(db, "select count(*) from sessions where space_id='group'"));
            using (var backup = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Join(dir.FullName, "before-registration.db"),
                Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString()))
            {
                backup.Open();
                Assert.Equal(1L, Query(backup, "select count(*) from sessions"));
                Assert.Equal("原记录", Query(backup, "select title from sessions"));
            }
            var backupPath = Path.Join(dir.FullName, "before-registration.db");
            var before = File.ReadAllBytes(backupPath);
            Assert.Throws<InvalidDataException>(() => index.Register(id, project, "PRIVATE"));
            Assert.Equal(before, File.ReadAllBytes(backupPath));
            Assert.Equal(2L, Query(db, "select count(*) from sessions"));
            Query(db, "insert into sessions(id,user_id,transport) values('other','OTHER','local')");
            Assert.False(index.Available("PRIVATE"));
            Assert.Throws<InvalidDataException>(() => index.Register(Guid.NewGuid().ToString(), project, "PRIVATE"));
            Assert.Equal(3L, Query(db, "select count(*) from sessions"));
        }
        finally { dir.Delete(true); }
    }

    /// <summary>无法创建备份或存在额外触发器时不得写入工作库。</summary>
    [Fact]
    public void UnverifiedDatabaseOrBackupFailureBlocksWrites()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var db = Seed(dir.FullName);
            var index = new WorkBuddyIndex(db.DataSource, db.DataSource, "PRIVATE");
            Assert.ThrowsAny<IOException>(() => index.Register(Guid.NewGuid().ToString(), new("demo", dir.FullName), "PRIVATE"));
            Assert.Equal(1L, Query(db, "select count(*) from sessions"));
            Query(db, "create trigger changed after insert on sessions begin select 1; end");
            Assert.False(index.Available("PRIVATE"));
        }
        finally { dir.Delete(true); }
    }

    /// <summary>模拟停在部分回复的长任务。导入下一批消息不受阻，停止与完成都不覆盖新草稿或跳到旧会话。</summary>
    [LoopbackFact]
    public async Task BackgroundTurnKeepsNewDraftAndNeverOpensUnfinishedSession()
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var mode in new[] { "new-stop", "new-long" })
        {
            var dir = Directory.CreateTempSubdirectory();
            try
            {
                using var db = Seed(dir.FullName);
                var script = Path.Join(Path.GetDirectoryName(Environment.GetEnvironmentVariable("BRIDGE_ACP_FIXTURE")),
                    "workbuddy_cli_fixture.py");
                var setup = new CodeBuddySetup(dir.FullName, Path.Join(dir.FullName, "tools"), () => () =>
                    new ProcessStartInfo(Environment.GetEnvironmentVariable("BRIDGE_PYTHON")!)
                    {
                        ArgumentList = { "-I", script, mode, dir.FullName, "" }
                    });
                var agent = new WorkBuddyCliAgent(dir.FullName, setup.Find(), setup);
                var links = new List<Uri>();
                using var vm = new MainViewModel([agent], new SimulatedDesktop(), uri =>
                {
                    links.Add(uri);
                    return Task.FromResult(true);
                });
                await vm.RefreshCommand.ExecuteAsync(null);
                vm.SelectedProject = Assert.Single(vm.Projects);
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                while (vm.Loading) await Task.Delay(10, limit.Token);
                var old = vm.Conversations.Single(c => c.Id != null);
                vm.SelectedConversation = vm.Conversations.Single(c => c.Id == null);
                vm.Quote = "样例";
                vm.Instruction = "整理";
                var sending = vm.SendCommand.ExecuteAsync(null);
                while (!sending.IsCompleted && !vm.WorkBuddyProgress.Contains("7 个字符"))
                    await Task.Delay(20, limit.Token);
                Assert.True(vm.WorkBuddyRunning, vm.Status);
                Assert.Contains("新建", vm.WorkBuddyTask);
                Assert.DoesNotContain("PRIVATE", vm.WorkBuddyProgress);
                Assert.False(vm.Busy);
                Assert.Null(vm.ReceiptLink);
                Assert.Empty(links);
                Assert.Equal(1L, Query(db, "select count(*) from sessions"));
                await vm.FromToolbarAsync(0, new("下一批", []));
                vm.Instruction = "新的要求";
                vm.SelectedConversation = old;
                Assert.False(vm.CanSend);
                if (mode == "new-stop") await vm.StopWorkBuddyCommand.ExecuteAsync(null);
                else File.WriteAllText(Path.Join(dir.FullName, "allow-finish"), "");
                await sending.WaitAsync(limit.Token);
                Assert.True(vm.CanSend);
                Assert.False(vm.WorkBuddyRunning);
                Assert.Empty(links);
                Assert.Same(old, vm.SelectedConversation);
                Assert.Equal("下一批", vm.Quote);
                Assert.Equal("新的要求", vm.Instruction);
                Assert.Single(File.ReadAllLines(Path.Join(dir.FullName, "started")));
                if (mode == "new-stop")
                {
                    Assert.Contains("新对话未登记", vm.WorkBuddyNotice);
                    Assert.Equal(1L, Query(db, "select count(*) from sessions"));
                    Assert.Null(vm.ReceiptLink);
                    Assert.True(vm.HasWorkBuddyDraft);
                    vm.ClearCommand.Execute(null);
                    vm.RestoreWorkBuddyCommand.Execute(null);
                    Assert.Equal("样例", vm.Quote);
                    Assert.Equal("整理", vm.Instruction);
                }
                else
                {
                    var created = Assert.IsType<string>(Query(db, "select id from sessions where title <> '原记录'"));
                    Assert.NotEqual(old.Id, created);
                    Assert.Contains(created[..8], Assert.IsType<string>(Query(db, "select title from sessions where title <> '原记录'")));
                    Assert.Equal(new Uri($"workbuddy-ai://chat/{created}"), vm.ReceiptLink);
                    Assert.Contains(created[..8], vm.WorkBuddyTask);
                }
            }
            finally { dir.Delete(true); }
        }
    }

    /// <summary>打开只能发生在会话可查询之后。没有标题的首轮可立即续发，缺文件和错误目录均不得打开空页面。</summary>
    [LoopbackFact]
    public async Task OpenOnlyAfterConfirmedRegistration()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var db = Seed(dir.FullName);
            var mode = "new-ok";
            var expected = "";
            var script = Path.Join(Path.GetDirectoryName(Environment.GetEnvironmentVariable("BRIDGE_ACP_FIXTURE")),
                "workbuddy_cli_fixture.py");
            var setup = new CodeBuddySetup(dir.FullName, Path.Join(dir.FullName, "tools"), () => () =>
                new ProcessStartInfo(Environment.GetEnvironmentVariable("BRIDGE_PYTHON")!)
                {
                    ArgumentList = { "-I", script, mode, dir.FullName, expected }
                });
            var agent = new WorkBuddyCliAgent(dir.FullName, setup.Find(), setup);
            var links = new List<Uri>();
            using var vm = new MainViewModel([agent], new SimulatedDesktop(), uri =>
            {
                if (Query(db, "select count(*) from sessions") is 2L) links.Add(uri);
                return Task.FromResult(true);
            });
            await vm.RefreshCommand.ExecuteAsync(null);
            Assert.True(agent.CanCreateConversation);
            vm.SelectedProject = Assert.Single(vm.Projects);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (vm.Loading) await Task.Delay(10, limit.Token);
            foreach (var scenario in new[] { "new-ok", "resume", "new-wrong", "new-missing", "new-mismatch" })
            {
                mode = scenario;
                links.Clear();
                vm.Quote = "样例";
                vm.Instruction = "整理";
                vm.SelectedConversation = vm.Conversations.Single(c => c.Id == (mode == "resume" ? expected : null));
                if (mode != "resume") Assert.Contains("备份", vm.AgentHint);
                await vm.SendCommand.ExecuteAsync(null);
                Assert.Equal(2L, Query(db, "select count(*) from sessions"));
                if (mode is "new-ok" or "resume")
                {
                    var current = vm.Conversations.Single(c => c.Title.StartsWith("桥接对话", StringComparison.Ordinal));
                    expected = current.Id!;
                    Assert.Equal(new Uri($"workbuddy-ai://chat/{expected}"), links.Last());
                    Assert.Equal(links.Last(), vm.ReceiptLink);
                    Assert.Empty(vm.Quote);
                }
                else
                {
                    Assert.Empty(links);
                    Assert.Null(vm.ReceiptLink);
                    if (mode == "new-mismatch") Assert.Empty(vm.Receipt);
                    else
                    {
                        Assert.Contains("CLI 已完成", vm.Receipt);
                        Assert.Contains("勿重复发送", vm.Status);
                        Assert.Empty(vm.Quote);
                    }
                }
            }
            Assert.Equal(5, File.ReadAllLines(Path.Join(dir.FullName, "started")).Length);
        }
        finally { dir.Delete(true); }
    }
}
