// Services/OllamaClient.cs
using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace MeowServer;

public class OllamaClient
{
    private readonly HttpClient _httpClient;
    private readonly IConfiguration _config;
    private readonly string _ollamaUrl;
    private readonly string _connectionString;

    public OllamaClient(IConfiguration config)
    {
        _config = config;
        _ollamaUrl = config.GetConnectionString("OllamaUrl") ?? "http://localhost:11434";
        _connectionString = config.GetConnectionString("DefaultConnection") ?? "Data Source=kitty.db";
        _httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(8) };
    }

    public async Task<string> ChatAsync(string model, List<Message> messages, string contextPrompt = "")
    {
        // Build messages with context injection
        var messagesWithContext = new List<Message>(messages);

        if (!string.IsNullOrWhiteSpace(contextPrompt))
        {
            messagesWithContext.Insert(0, new Message
            {
                Role = "system",
                Content = contextPrompt
            });
        }

        var request = new OllamaChatRequest
        {
            Model = model,
            Messages = messagesWithContext.Select(m => new OllamaMessage
            {
                Role = m.Role,
                Content = m.Content
            }).ToList(),
            Stream = false
        };

        try
        {
            var response = await _httpClient.PostAsJsonAsync(
                $"{_ollamaUrl}/api/chat",
                request
            );

            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                throw new Exception($"Ollama error: {response.StatusCode} - {error}");
            }

            var result = await response.Content.ReadFromJsonAsync<OllamaChatResponse>(); 
            return result.Message.Content;
        }
        catch (HttpRequestException ex)
        {
            throw new Exception($"Failed to connect to Ollama at {_ollamaUrl}.", ex);
        }
        catch (Exception ex)
        {
            throw new Exception("An error occurred while communicating with Ollama.", ex);
        }
    }

    public async Task<string> SummarizeAsync(string model, List<Message> messages)
    {
        Console.WriteLine($"[SUMMARIZE] Starting with {messages.Count} messages");

        var summaryPrompt = new Message
        {
            Role = "user",
            Content =
@"

Summarize this conversation preserving enough detail that a future reader 
could continue it naturally without losing context.

Include:
- Topics discussed and the KEY DETAILS within each topic (not just topic names)
- Specific facts, claims, or quotes that came up
- User's stated opinions, expertise, or personal context
- Any questions left open or unresolved
- Decisions made or conclusions reached

Rules:
- Do NOT invent or extrapolate
- Do NOT pad with fluff
- Preserve specifics over generalities 
- Plain text output only

"
        };

        var messagesForSummary = new List<Message>(messages) { summaryPrompt };

        var result = await ChatAsync(model, messagesForSummary);
        Console.WriteLine($"[SUMMARIZE] Result: {result}");
        return result;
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

    public async Task<bool> HealthCheckAsync()
    {
        try
        {
            var response = await _httpClient.GetAsync($"{_ollamaUrl}/api/tags");
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }
}

// Ollama API models
public class OllamaChatRequest
{
    public string Model { get; set; }
    public List<OllamaMessage> Messages { get; set; }
    public bool Stream { get; set; }
}

public class OllamaMessage
{
    public string Role { get; set; }
    public string Content { get; set; }
}

public class OllamaChatResponse
{
    public string Model { get; set; }
    public OllamaMessage Message { get; set; }
    public bool Done { get; set; }
}