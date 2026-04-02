using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace MeowServer;

public class MarsupialDb
{
    private readonly string _connectionString;

    public MarsupialDb(IConfiguration configuration)
    {
        _connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? "Data Source=kitty.db";
    }

    public async Task InitializeDatabaseAsync()
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        using var command = connection.CreateCommand();
        command.CommandText = @"
            CREATE TABLE IF NOT EXISTS sessions (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                started_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
                ended_at DATETIME,
                raw_log TEXT
            );

            CREATE TABLE IF NOT EXISTS kittens (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                session_id INTEGER NOT NULL REFERENCES sessions(id),
                summary TEXT NOT NULL,
                model TEXT,
                quality INTEGER DEFAULT 5,
                created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP
            );

            CREATE TABLE IF NOT EXISTS phrases (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                phrase TEXT NOT NULL UNIQUE
            );

            CREATE TABLE IF NOT EXISTS kitten_phrases (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                kitten_id INTEGER NOT NULL REFERENCES kittens(id),
                phrase_id INTEGER NOT NULL REFERENCES phrases(id),
                weight INTEGER DEFAULT 1
            );

            CREATE TABLE IF NOT EXISTS session_context (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                session_id INTEGER NOT NULL REFERENCES sessions(id),
                kitten_id INTEGER NOT NULL REFERENCES kittens(id),
                injected_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP
            );

            CREATE VIRTUAL TABLE IF NOT EXISTS kitten_search 
            USING fts5(summary, phrases, tokenize='porter ascii');
        ";

        await command.ExecuteNonQueryAsync();
    }

    public async Task<int> CreateSessionAsync()
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO sessions (started_at) VALUES (CURRENT_TIMESTAMP); SELECT last_insert_rowid();";

        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result);
    }

    public async Task StoreKittenAsync(int sessionId, string summary, string model)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO kittens (session_id, summary, model, quality)
            VALUES (@sessionId, @summary, @model, 5);
            SELECT last_insert_rowid();
        ";
        command.Parameters.AddWithValue("@sessionId", sessionId);
        command.Parameters.AddWithValue("@summary", summary);
        command.Parameters.AddWithValue("@model", model);

        var kittenId = Convert.ToInt32(await command.ExecuteScalarAsync());

        // Extract phrases and link them
        await LinkPhrasesToKittenAsync(connection, kittenId, summary);

        // Update FTS5 index
        await UpdateFtsIndexAsync(connection, kittenId, summary);
    }

    private async Task LinkPhrasesToKittenAsync(SqliteConnection connection, int kittenId, string summary)
    {
        var phrases = ExtractPhrases(summary);

        foreach (var phrase in phrases)
        {
            using var command = connection.CreateCommand();
            command.CommandText = @"
                INSERT OR IGNORE INTO phrases (phrase) VALUES (@phrase);
                SELECT id FROM phrases WHERE phrase = @phrase;
            ";
            command.Parameters.AddWithValue("@phrase", phrase);

            var phraseId = Convert.ToInt32(await command.ExecuteScalarAsync());

            using var linkCommand = connection.CreateCommand();
            linkCommand.CommandText = @"
                INSERT INTO kitten_phrases (kitten_id, phrase_id, weight)
                VALUES (@kittenId, @phraseId, 1)
            ";
            linkCommand.Parameters.AddWithValue("@kittenId", kittenId);
            linkCommand.Parameters.AddWithValue("@phraseId", phraseId);

            await linkCommand.ExecuteNonQueryAsync();
        }
    }

    private async Task UpdateFtsIndexAsync(SqliteConnection connection, int kittenId, string summary)
    {
        using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO kitten_search (rowid, summary, phrases)
            VALUES (@kittenId, @summary, @phrases)
        ";
        command.Parameters.AddWithValue("@kittenId", kittenId);
        command.Parameters.AddWithValue("@summary", summary);
        command.Parameters.AddWithValue("@phrases", string.Join(" ", ExtractPhrases(summary)));

        await command.ExecuteNonQueryAsync();
    }

    public async Task<List<string>> QueryKittensAsync(string query)
    {
        var phrases = ExtractPhrases(query);
        var matchQuery = string.Join(" OR ", phrases.Select(p => $"{p}*"));

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        using var command = connection.CreateCommand();
        command.CommandText = $@"
            SELECT DISTINCT k.summary
            FROM kittens k
            JOIN kitten_search ks ON k.id = ks.rowid
            WHERE ks.kitten_search MATCH '{matchQuery}'
            AND k.quality >= 3
            ORDER BY k.created_at DESC
        ";
        //////limit 5?  wtf!


        var results = new List<string>();
        using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            string one = reader.GetString(0);
            System.Console.WriteLine(one.Substring(0, 100));
            results.Add(one);
        }

        return results;
    }

    public async Task SetQualityAsync(int kittenId, int quality)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE kittens SET quality = @quality WHERE id = @id";
        command.Parameters.AddWithValue("@quality", quality);
        command.Parameters.AddWithValue("@id", kittenId);

        await command.ExecuteNonQueryAsync();
    }

    public async Task EndSessionAsync(int sessionId)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE sessions SET ended_at = CURRENT_TIMESTAMP WHERE id = @id";
        command.Parameters.AddWithValue("@id", sessionId);

        await command.ExecuteNonQueryAsync();
    }


    public async Task SaveSessionCatAsync(int sessionId, List<Message> messages)
    {
        var catJson = JsonSerializer.Serialize(messages);

        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        using var command = connection.CreateCommand();
        command.CommandText = @"
        UPDATE sessions 
        SET raw_log = @catJson 
        WHERE id = @sessionId
    ";
        command.Parameters.AddWithValue("@catJson", catJson);
        command.Parameters.AddWithValue("@sessionId", sessionId);

        await command.ExecuteNonQueryAsync();
    }

    public async Task<List<Message>> LoadSessionCatAsync(int sessionId)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();

        using var command = connection.CreateCommand();
        command.CommandText = @"
        SELECT raw_log FROM sessions WHERE id = @sessionId
    ";
        command.Parameters.AddWithValue("@sessionId", sessionId);

        var result = await command.ExecuteScalarAsync();

        if (result == null || result == DBNull.Value)
        {
            // Session doesn't exist, create new one
            return new List<Message>();
        }

        var catJson = result.ToString();
        var messages = JsonSerializer.Deserialize<List<Message>>(catJson) ?? new List<Message>();

        return messages;
    }

    private List<string> ExtractPhrases(string text)
    {
        // Simple phrase extraction — split on whitespace, remove stop words
        var stopWords = new HashSet<string>
        {
            "the", "a", "an", "and", "or", "but", "in", "on", "at", "to", "for",
            "of", "is", "was", "are", "be", "been", "being", "have", "has", "had",
            "do", "does", "did", "will", "would", "could", "should", "may", "might",
            "i", "you", "he", "she", "it", "we", "they", "what", "which", "who"
        };

        return text.ToLower()
            .Split(new[] { ' ', ',', '.', '!', '?', ';', ':' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(word => !stopWords.Contains(word) && word.Length > 2)
            .Distinct()
            .ToList();
    }
}