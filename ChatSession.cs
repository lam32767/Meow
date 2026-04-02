// Services/ChatSession.cs
using System.Text.Json;

namespace MeowServer;

public class ChatSession
{
    private readonly OllamaClient _ollama;
    private readonly MarsupialDb _marsupial;
    private readonly Dictionary<int, List<Message>> _sessions;
    private readonly SemaphoreSlim _sessionLock;

    public ChatSession(OllamaClient ollama, MarsupialDb marsupial)
    {
        _ollama = ollama;
        _marsupial = marsupial;
        _sessions = new Dictionary<int, List<Message>>();
        _sessionLock = new SemaphoreSlim(1, 1);
    }

    public async Task<ChatResponse> SendAsync(int sessionId, string userMessage)
    {
        await _sessionLock.WaitAsync();
        try
        {
            // Load session cat from DB if not in memory
            if (!_sessions.ContainsKey(sessionId))
            {
                List<Message> tester = await _marsupial.LoadSessionCatAsync(sessionId);
                if (tester != null && tester.Count > 0)
                {
                    _sessions[sessionId] = tester;
                }
                else
                {
                     sessionId = _marsupial.CreateSessionAsync().Result; // Create new session if not found
                    _sessions[sessionId] = await _marsupial.LoadSessionCatAsync(sessionId);
                }

            }

            var cat = _sessions[sessionId];

            // Add user message to cat
            cat.Add(new Message { Role = "user", Content = userMessage });

            // Query marsupial for relevant context
            var relevantKittens = await _marsupial.QueryKittensAsync(userMessage);
            var contextPrompt = BuildContextPrompt(relevantKittens);

            // Call Ollama with full cat + context
            var response = await _ollama.ChatAsync("ashlar-kurt", cat, contextPrompt);

            // Add response to cat
            cat.Add(new Message { Role = "assistant", Content = response });

            await _marsupial.StoreKittenAsync(sessionId, response, "ashlar-kurt");

            // Save cat to DB
            await _marsupial.SaveSessionCatAsync(sessionId, cat);

            // Background: compact if cat is getting huge
            if (cat.Count > 3)
            {
                _ = Task.Run(() => CompactCatAsync(sessionId, cat));
            }

            return new ChatResponse
            {
                SessionId = sessionId,
                Response = response
            };
        }
        finally
        {
            _sessionLock.Release();
        }
    }

    public async Task EndSessionAsync(int sessionId)
    {
        Console.WriteLine($"[END_SESSION] Starting for session {sessionId}");

        await _sessionLock.WaitAsync();
        try
        {
            // Load from DB if not in memory
            if (!_sessions.ContainsKey(sessionId))
            {
                _sessions[sessionId] = await _marsupial.LoadSessionCatAsync(sessionId);
            }

            var cat = _sessions[sessionId];
            Console.WriteLine($"[END_SESSION] Cat has {cat.Count} messages");

            if (cat.Count == 0)
            {
                Console.WriteLine($"[END_SESSION] Empty cat, nothing to summarize");
                return;
            }

            // Summarize the entire cat into a kitten
            var kitten = await _ollama.SummarizeAsync("llama3.2:3b", cat);
            Console.WriteLine($"[END_SESSION] Kitten generated: {kitten.Substring(0, Math.Min(100, kitten.Length))}...");

            // Store kitten in marsupial
            await _marsupial.StoreKittenAsync(sessionId, kitten, "ashlar-kurt");
            Console.WriteLine($"[END_SESSION] Kitten stored");

            // Mark session as ended
            await _marsupial.EndSessionAsync(sessionId);
            Console.WriteLine($"[END_SESSION] Session marked ended");

            // Dump the cat from memory
            _sessions.Remove(sessionId);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[END_SESSION] ERROR: {ex.Message}\n{ex.StackTrace}");
        }
        finally
        {
            _sessionLock.Release();
        }
    }




    private async Task CompactCatAsync(int sessionId, List<Message> cat)
    {
        // Summarize oldest 10 turns
        var oldTurns = cat.Take(10).ToList();
        var summary = await _ollama.SummarizeAsync("llama3.2:3b", oldTurns);

        await _sessionLock.WaitAsync();
        try
        {
            // Replace old turns with summary
            cat.RemoveRange(0, 10);
            cat.Insert(0, new Message
            {
                Role = "system",
                Content = $"[COMPACTED SUMMARY]\n{summary}"
            });
        }
        finally
        {
            _sessionLock.Release();
        }
    }

    private string BuildContextPrompt(List<string> kittens)
    {
        if (!kittens.Any())
            return "";

        return "\n[RELEVANT CONTEXT FROM MEMORY]\n" + string.Join("\n---\n", kittens);
    }
}

public class Message
{
    public string Role { get; set; } // "user", "assistant", "system"
    public string Content { get; set; }
}