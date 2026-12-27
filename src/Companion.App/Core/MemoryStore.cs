using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Companion.Core;

/// <summary>
/// Память между запусками: SQLite-файл рядом с приложением (по умолчанию
/// data/memory.db). Хранит факты о собеседнике, последние реплики диалога
/// и краткую выжимку старых разговоров. Все методы терпимы к сбоям:
/// если база не открылась, приложение работает дальше без памяти.
/// </summary>
public sealed class MemoryStore : IDisposable
{
    private readonly object _gate = new();
    private readonly string _connectionString = "";

    public string FilePath { get; }
    public bool IsAvailable { get; private set; }
    public string? Error { get; private set; }

    public MemoryStore(string path)
    {
        FilePath = path;

        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            _connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Shared
            }.ToString();

            Init();
            IsAvailable = true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            IsAvailable = false;
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void Init()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS facts (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                text TEXT NOT NULL COLLATE NOCASE UNIQUE,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS messages (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                role TEXT NOT NULL,
                content TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS meta (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }

    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    public static string NormalizeFact(string text)
    {
        text = text.Trim();
        text = text.TrimStart(',', ':', ';', '-', '\u2014', '\u2013', ' ');
        while (text.Contains("  ")) text = text.Replace("  ", " ");
        if (text.Length > 240) text = text[..240].TrimEnd();
        return text.Trim();
    }

    // ---------- факты ----------

    public bool AddFact(string text)
    {
        if (!IsAvailable) return false;

        text = NormalizeFact(text);
        if (text.Length < 2) return false;

        lock (_gate)
        {
            try
            {
                using var connection = Open();
                using var command = connection.CreateCommand();
                command.CommandText = "INSERT OR IGNORE INTO facts(text, created_at) VALUES($text, $at)";
                command.Parameters.AddWithValue("$text", text);
                command.Parameters.AddWithValue("$at", Now());
                return command.ExecuteNonQuery() > 0;
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>Последние факты в хронологическом порядке (самые свежие - в конце).</summary>
    public List<string> GetFacts(int limit = 20)
    {
        var list = new List<string>();
        if (!IsAvailable) return list;

        lock (_gate)
        {
            try
            {
                using var connection = Open();
                using var command = connection.CreateCommand();
                command.CommandText =
                    "SELECT text FROM (SELECT id, text FROM facts ORDER BY id DESC LIMIT $limit) ORDER BY id ASC";
                command.Parameters.AddWithValue("$limit", Math.Max(1, limit));

                using var reader = command.ExecuteReader();
                while (reader.Read()) list.Add(reader.GetString(0));
            }
            catch (Exception ex)
            {
                Error = ex.Message;
            }
        }

        return list;
    }

    /// <summary>Удаляет факты, в тексте которых встречается фрагмент. Возвращает, сколько удалено.</summary>
    public int RemoveFacts(string fragment)
    {
        if (!IsAvailable) return 0;

        fragment = NormalizeFact(fragment);
        if (fragment.Length < 2) return 0;

        lock (_gate)
        {
            try
            {
                using var connection = Open();
                using var command = connection.CreateCommand();

                var escaped = fragment
                    .Replace("\\", "\\\\")
                    .Replace("%", "\\%")
                    .Replace("_", "\\_");

                command.CommandText = "DELETE FROM facts WHERE text LIKE $q ESCAPE '\\'";
                command.Parameters.AddWithValue("$q", "%" + escaped + "%");
                return command.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                return 0;
            }
        }
    }

    // ---------- реплики диалога ----------

    public void AddMessage(string role, string content)
    {
        if (!IsAvailable) return;

        content = content.Trim();
        if (content.Length == 0) return;
        if (content.Length > 4000) content = content[..4000];

        lock (_gate)
        {
            try
            {
                using var connection = Open();

                using (var command = connection.CreateCommand())
                {
                    command.CommandText =
                        "INSERT INTO messages(role, content, created_at) VALUES($role, $content, $at)";
                    command.Parameters.AddWithValue("$role", role);
                    command.Parameters.AddWithValue("$content", content);
                    command.Parameters.AddWithValue("$at", Now());
                    command.ExecuteNonQuery();
                }

                // страховка, если выжимка давно не удавалась: не копим историю бесконечно
                using (var prune = connection.CreateCommand())
                {
                    prune.CommandText =
                        "DELETE FROM messages WHERE id NOT IN (SELECT id FROM messages ORDER BY id DESC LIMIT 160)";
                    prune.ExecuteNonQuery();
                }
            }
            catch (Exception ex)
            {
                Error = ex.Message;
            }
        }
    }

    public List<ChatMessage> LoadRecentMessages(int limit = 16)
    {
        var list = new List<ChatMessage>();
        if (!IsAvailable) return list;

        lock (_gate)
        {
            try
            {
                using var connection = Open();
                using var command = connection.CreateCommand();
                command.CommandText =
                    "SELECT role, content FROM (SELECT id, role, content FROM messages ORDER BY id DESC LIMIT $limit) ORDER BY id ASC";
                command.Parameters.AddWithValue("$limit", Math.Max(1, limit));

                using var reader = command.ExecuteReader();
                while (reader.Read())
                    list.Add(new ChatMessage(reader.GetString(0), reader.GetString(1)));
            }
            catch (Exception ex)
            {
                Error = ex.Message;
            }
        }

        return list;
    }

    /// <summary>
    /// Забирает самые старые реплики, оставляя свежие <paramref name="keepRecent"/> на месте:
    /// из них модель сделает краткую выжимку, после чего они будут удалены.
    /// </summary>
    public (List<long> Ids, string Dialog) TakeOldMessagesForSummary(int keepRecent, int batch)
    {
        var ids = new List<long>();
        var dialog = new StringBuilder();
        if (!IsAvailable) return (ids, "");

        lock (_gate)
        {
            try
            {
                using var connection = Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT id, role, content FROM messages
                    WHERE id NOT IN (SELECT id FROM messages ORDER BY id DESC LIMIT $keep)
                    ORDER BY id ASC LIMIT $batch
                    """;
                command.Parameters.AddWithValue("$keep", Math.Max(0, keepRecent));
                command.Parameters.AddWithValue("$batch", Math.Max(1, batch));

                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    ids.Add(reader.GetInt64(0));
                    var role = reader.GetString(1);
                    var speaker = role.Equals("assistant", StringComparison.OrdinalIgnoreCase)
                        ? "Femme Soule"
                        : "Пользователь";
                    dialog.Append(speaker).Append(": ").AppendLine(reader.GetString(2));
                }
            }
            catch (Exception ex)
            {
                Error = ex.Message;
            }
        }

        return (ids, dialog.ToString());
    }

    public void DeleteMessages(IReadOnlyList<long> ids)
    {
        if (!IsAvailable || ids.Count == 0) return;

        lock (_gate)
        {
            try
            {
                using var connection = Open();
                using var command = connection.CreateCommand();
                var names = new List<string>();
                for (var i = 0; i < ids.Count; i++)
                {
                    var name = "$id" + i;
                    names.Add(name);
                    command.Parameters.AddWithValue(name, ids[i]);
                }

                command.CommandText = $"DELETE FROM messages WHERE id IN ({string.Join(", ", names)})";
                command.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Error = ex.Message;
            }
        }
    }

    // ---------- выжимка и служебные значения ----------

    public string? GetSummary() => GetMeta("summary");

    public void SetSummary(string summary) => SetMeta("summary", summary.Trim());

    public string? GetMeta(string key)
    {
        if (!IsAvailable) return null;

        lock (_gate)
        {
            try
            {
                using var connection = Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT value FROM meta WHERE key = $key";
                command.Parameters.AddWithValue("$key", key);
                return command.ExecuteScalar() as string;
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                return null;
            }
        }
    }

    public void SetMeta(string key, string value)
    {
        if (!IsAvailable) return;

        lock (_gate)
        {
            try
            {
                using var connection = Open();
                using var command = connection.CreateCommand();
                command.CommandText =
                    "INSERT INTO meta(key, value) VALUES($key, $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value";
                command.Parameters.AddWithValue("$key", key);
                command.Parameters.AddWithValue("$value", value);
                command.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Error = ex.Message;
            }
        }
    }

    // ---------- для промпта ----------

    /// <summary>
    /// Блок памяти для системного промпта. maxFacts и maxSummaryChars позволяют ужать его,
    /// если характер, история и выдержки из интернета не помещаются в контекст модели.
    /// </summary>
    public string BuildPromptSection(int maxFacts = 20, int maxSummaryChars = 900)
    {
        if (!IsAvailable) return "";

        var facts = GetFacts(maxFacts);
        var summary = GetSummary();

        if (facts.Count == 0 && string.IsNullOrWhiteSpace(summary)) return "";

        var sb = new StringBuilder();
        sb.AppendLine("Что ты помнишь о своём милом (используй естественно, не пересказывай всё подряд без повода):");

        foreach (var fact in facts)
            sb.Append("- ").AppendLine(fact);

        if (!string.IsNullOrWhiteSpace(summary))
        {
            var text = summary.Trim();
            if (maxSummaryChars > 0 && text.Length > maxSummaryChars)
                text = text[..maxSummaryChars].TrimEnd() + "…";
            sb.Append("Из прошлых разговоров: ").AppendLine(text);
        }

        return sb.ToString().Trim();
    }

    /// <summary>Стереть факты, историю и выжимку. Настройки и настроение не трогаем.</summary>
    public void ClearAll()
    {
        if (!IsAvailable) return;

        lock (_gate)
        {
            try
            {
                using var connection = Open();
                using var command = connection.CreateCommand();
                command.CommandText =
                    "DELETE FROM facts; DELETE FROM messages; DELETE FROM meta WHERE key = 'summary';";
                command.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Error = ex.Message;
            }
        }
    }

    public void Dispose()
    {
        // соединения короткие и пулятся, закрывать нечего
    }
}
