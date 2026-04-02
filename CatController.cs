using Microsoft.AspNetCore.Mvc;

namespace MeowServer;

[ApiController]
[Route("api/[controller]")]
public class ChatController : ControllerBase
{
    private readonly ChatSession _chatSession;
    private readonly MarsupialDb _marsupialDb;

    public ChatController(ChatSession chatSession, MarsupialDb marsupialDb)
    {
        _chatSession = chatSession;
        _marsupialDb = marsupialDb;
    }

    // POST /api/chat
    [HttpPost]
    public async Task<IActionResult> SendMessage([FromBody] ChatRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Message))
            return BadRequest("Message cannot be empty");

        var response = await _chatSession.SendAsync(request.SessionId, request.Message.Replace("'", "''"));
        return Ok(response);
    }

    // POST /api/chat/session/end
    [HttpPost("session/end")]
    public async Task<IActionResult> EndSession([FromBody] SessionRequest request)
    {
        await _chatSession.EndSessionAsync(request.SessionId);
        return Ok("Session ended, cat generated");
    }

    // GET /api/chat/kittens?q=job
    [HttpGet("kittens")]
    public async Task<IActionResult> QueryKittens([FromQuery] string q)
    {
        if (string.IsNullOrWhiteSpace(q))
            return BadRequest("Query cannot be empty");

        var results = await _marsupialDb.QueryKittensAsync(q);
        return Ok(results);
    }

    // PATCH /api/chat/kittens/{id}/quality
    [HttpPatch("kittens/{id}/quality")]
    public async Task<IActionResult> SetKittyQuality(int id, [FromBody] int quality)
    {
        if (quality < 1 || quality > 10)
            return BadRequest("Quality must be 1-10");

        await _marsupialDb.SetQualityAsync(id, quality);
        return Ok($"Kitten {id} quality set to {quality}");
    }
}

// Models for requests
public class ChatRequest
{
    public int SessionId { get; set; }
    public string Message { get; set; }
}

public class SessionRequest
{
    public int SessionId { get; set; }
}

public class ChatResponse
{
    public int SessionId { get; set; }
    public string Response { get; set; }
}