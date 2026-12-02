using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace GameTranslator.Core.Services;

public sealed record TranslationLookupResult(
    string OriginalText,
    string TranslatedText,
    bool Found,
    double LatencyMs);

public sealed partial class TranslationDatabaseService : IDisposable
{
    private SqliteConnection? _connection;
    private readonly ConcurrentDictionary<string, string> _memoryCache = new();
    private bool _cacheLoaded;

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex RichTextTagRegex();

    public string? DatabasePath { get; private set; }
    public int CachedEntryCount => _memoryCache.Count;

    public void Open(string dbPath, bool preloadIntoMemory = true)
    {
        Close();
        DatabasePath = dbPath;

        var connString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        _connection = new SqliteConnection(connString);
        _connection.Open();
        EnsureSchema();

        if (preloadIntoMemory)
        {
            LoadMemoryCache();
        }
    }

    public void EnsureSchema()
    {
        if (_connection is null)
            throw new InvalidOperationException("Database is not open.");

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS translations (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                text_hash TEXT NOT NULL UNIQUE,
                source_text TEXT NOT NULL,
                target_text TEXT NOT NULL,
                context TEXT
            );
            CREATE INDEX IF NOT EXISTS idx_text_hash ON translations(text_hash);
            """;
        cmd.ExecuteNonQuery();
    }

    public void LoadMemoryCache()
    {
        if (_connection is null) return;

        _memoryCache.Clear();
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT text_hash, target_text FROM translations;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var hash = reader.GetString(0);
            var target = reader.GetString(1);
            _memoryCache[hash] = target;
        }
        _cacheLoaded = true;
    }

    public void UpsertTranslation(string sourceText, string targetText, string? context = null)
    {
        if (_connection is null)
            throw new InvalidOperationException("Database is not open.");

        var hash = ComputeSha256(sourceText);
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO translations (text_hash, source_text, target_text, context)
            VALUES ($hash, $source, $target, $ctx)
            ON CONFLICT(text_hash) DO UPDATE SET
                source_text = excluded.source_text,
                target_text = excluded.target_text,
                context = excluded.context;
            """;
        cmd.Parameters.AddWithValue("$hash", hash);
        cmd.Parameters.AddWithValue("$source", sourceText.Trim());
        cmd.Parameters.AddWithValue("$target", targetText.Trim());
        cmd.Parameters.AddWithValue("$ctx", (object?)context ?? DBNull.Value);
        cmd.ExecuteNonQuery();

        if (_cacheLoaded)
        {
            _memoryCache[hash] = targetText.Trim();
        }
    }

    public string? QueryTranslationByHash(string hash)
    {
        if (_cacheLoaded && _memoryCache.TryGetValue(hash, out var cached))
        {
            return cached;
        }

        if (_connection is null) return null;

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT target_text FROM translations WHERE text_hash = $hash LIMIT 1;";
        cmd.Parameters.AddWithValue("$hash", hash);
        var result = cmd.ExecuteScalar();
        return result as string;
    }

    public TranslationLookupResult Translate(string originalText)
    {
        var sw = Stopwatch.StartNew();
        if (string.IsNullOrWhiteSpace(originalText))
        {
            sw.Stop();
            return new TranslationLookupResult(originalText, originalText, false, sw.Elapsed.TotalMilliseconds);
        }

        var hash = ComputeSha256(originalText);
        var translated = QueryTranslationByHash(hash);
        sw.Stop();

        return translated is not null
            ? new TranslationLookupResult(originalText, translated, true, sw.Elapsed.TotalMilliseconds)
            : new TranslationLookupResult(originalText, originalText, false, sw.Elapsed.TotalMilliseconds);
    }

    public static string NormalizeText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var stripped = RichTextTagRegex().Replace(text, string.Empty);
        return WhitespaceRegex().Replace(stripped.Trim(), " ");
    }

    public static string ComputeSha256(string text)
    {
        var normalized = NormalizeText(text);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public void Close()
    {
        _memoryCache.Clear();
        _cacheLoaded = false;
        if (_connection is not null)
        {
            var conn = _connection;
            _connection = null;
            conn.Close();
            conn.Dispose();
            SqliteConnection.ClearPool(conn);
        }
        DatabasePath = null;
    }

    public void Dispose() => Close();
}
