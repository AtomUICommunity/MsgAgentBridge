using Microsoft.Data.Sqlite;
using MsgAgentBridge.Routing.Models;

namespace MsgAgentBridge.WorkBuddy.Services;

/// <summary>只为本次独立 CLI 新建的会话补充桌面索引。对未知结构、多账号或关联不明确的目录拒绝写入。</summary>
/// <param name="database">已存在的 WorkBuddy AI 数据库，禁止隐式创建。</param>
/// <param name="backups">桥接器用户目录中的独立备份目录。</param>
/// <param name="account">CLI 握手确认的账号标识，只用于本地归属校验。</param>
internal sealed class WorkBuddyIndex(string database, string backups, string account)
{
    /// <summary>排除不同账号、已移除、本机之外和后台自动化任务。</summary>
    private const string Local = """
        user_id=$account AND transport='local' AND deleted_at IS NULL AND status<>'archived'
        AND coalesce(is_background_automation,0)=0
        """;

    /// <summary>检查账号和表结构，不在枚举项目时写入或创建数据库。</summary>
    internal bool Available(string? user)
    {
        if (string.IsNullOrWhiteSpace(user) || user != account) return false;
        try
        {
            using var db = Connect(database, SqliteOpenMode.ReadOnly);
            Validate(db, null);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>CLI 记录通常没有 aiTitle。只从当前账号的索引取回标题和目录，用于和文件头双向核对。</summary>
    internal Dictionary<string, (string Root, string Title)> ReadTitles()
    {
        using var db = Connect(database, SqliteOpenMode.ReadOnly);
        using var command = db.CreateCommand();
        command.CommandText = $"SELECT id,cwd,coalesce(nullif(custom_title,''),title,'') FROM sessions WHERE {Local}";
        command.Parameters.AddWithValue("$account", account);
        using var rows = command.ExecuteReader();
        var titles = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        while (rows.Read())
            titles.Add(rows.GetString(0), (rows.GetString(1), rows.GetString(2).ReplaceLineEndings(" ")));
        return titles;
    }

    /// <summary>提交前再次核对账号，在同一写锁下备份、插入并检查。失败时释放事务自动回滚，已有 ID 永不覆盖。</summary>
    /// <param name="id">本次生成并由 CLI 确认的新 ID。</param>
    /// <param name="project">已与 CLI 会话文件核实的工作目录。</param>
    /// <param name="user">本轮执行结束后重新检测的 CLI 账号。</param>
    internal void Register(string id, Project project, string? user)
    {
        if (user != account || !Guid.TryParseExact(id, "D", out _) || !Directory.Exists(project.Root))
            throw new InvalidDataException();
        using var db = Connect(database, SqliteOpenMode.ReadWrite);
        using var transaction = db.BeginTransaction(deferred: false);
        Validate(db, transaction);
        // 在锁内先检查冲突，避免重复请求用已登记的状态替换原始备份。
        using var existing = db.CreateCommand();
        existing.Transaction = transaction;
        existing.CommandText = "SELECT 1 FROM sessions WHERE id=$id COLLATE NOCASE LIMIT 1";
        existing.Parameters.AddWithValue("$id", id);
        if (existing.ExecuteScalar() != null) throw new InvalidDataException();
        Backup();
        using var insert = db.CreateCommand();
        insert.Transaction = transaction;
        // 同目录只继承唯一可确认的空间归属。不要复制权限、模型、插件、自动化或其他会话配置。
        insert.CommandText = $"""
            INSERT INTO sessions(id,cwd,user_id,title,status,created_at,updated_at,last_activity_at,
                                 source_mode,mode,transport,space_id)
            VALUES($id,$cwd,$account,$title,'completed',$now,$now,$now,'craft','craft','local',
                (SELECT CASE WHEN count(DISTINCT space_id)=1 THEN min(space_id) END FROM sessions
                 WHERE {Local} AND cwd=$cwd COLLATE NOCASE AND space_id IN
                    (SELECT id FROM spaces WHERE user_id=$account AND transport='local' AND status='active'
                     AND (deleted_at IS NULL OR deleted_at<0))));
            """;
        var now = DateTimeOffset.Now;
        insert.Parameters.AddWithValue("$id", id);
        insert.Parameters.AddWithValue("$cwd", project.Root);
        insert.Parameters.AddWithValue("$account", account);
        insert.Parameters.AddWithValue("$title", $"桥接对话 {now:MM-dd HH:mm:ss} · {id[..8]}");
        insert.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        if (insert.ExecuteNonQuery() != 1) throw new InvalidDataException();
        transaction.Commit();
    }

    /// <summary>校验 5.13.4 本地表的关键列、主键、触发器与唯一账号。任何不兼容只影响新建入口。</summary>
    private void Validate(SqliteConnection db, SqliteTransaction? transaction)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT (SELECT count(*) FROM sqlite_schema WHERE type='table' AND name IN ('sessions','spaces'))=2
               AND NOT EXISTS(SELECT 1 FROM sqlite_schema WHERE type='trigger' AND tbl_name='sessions')
               AND EXISTS(SELECT 1 FROM pragma_table_info('sessions') WHERE name='id' AND pk=1)
               AND (SELECT count(*) FROM pragma_table_info('sessions') WHERE name IN
                   ('id','cwd','user_id','title','custom_title','status','created_at','updated_at','last_activity_at',
                    'source_mode','mode','transport','space_id','deleted_at','is_background_automation'))=15
               AND (SELECT count(*) FROM pragma_table_info('spaces') WHERE name IN
                   ('id','user_id','transport','status','deleted_at'))=5
               AND (SELECT count(DISTINCT user_id)=1 AND min(user_id)=$account FROM sessions
                    WHERE transport='local' AND deleted_at IS NULL)
            """;
        command.Parameters.AddWithValue("$account", account);
        if (command.ExecuteScalar() is not 1L) throw new InvalidDataException();
    }

    /// <summary>通过第二条只读连接包含已提交的 WAL 数据。校验临时副本后原子替换上一次自动备份。</summary>
    private void Backup()
    {
        Directory.CreateDirectory(backups);
        var temp = Path.Join(backups, $"{Guid.NewGuid():N}.tmp");
        using (new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        try
        {
            using (var source = Connect(database, SqliteOpenMode.ReadOnly))
            using (var copy = Connect(temp, SqliteOpenMode.ReadWrite))
            {
                source.BackupDatabase(copy);
                using var check = copy.CreateCommand();
                check.CommandText = "PRAGMA integrity_check";
                if (check.ExecuteScalar() is not "ok") throw new InvalidDataException();
            }
            File.Move(temp, Path.Join(backups, "before-registration.db"), true);
        }
        finally { File.Delete(temp); }
    }

    /// <summary>仅打开已存在的普通文件，不允许重定向到其他数据库。短暂等待写锁，关闭时立即释放文件。</summary>
    private static SqliteConnection Connect(string path, SqliteOpenMode mode)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException();
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = 2, ForeignKeys = true
        }.ToString());
        try
        {
            db.Open();
            using var settings = db.CreateCommand();
            settings.CommandText = "PRAGMA trusted_schema=OFF";
            settings.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }
}
