using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using VaultBackend.Data;
using VaultBackend.DTOs;
using VaultBackend.Services;

namespace VaultBackend.Controllers;

[ApiController]
[Route("api/matches")]
[Authorize]
public class MatchController(AppDbContext db, MatchResultService results) : ControllerBase
{
    private int UserId => int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);

    [HttpPost("{matchId}/report")]
    public Task<IActionResult> ReportScore(int matchId, [FromBody] ReportMatchDto dto) =>
        Execute(() => results.Report(matchId, UserId, dto));

    [HttpPost("{matchId}/confirm")]
    public Task<IActionResult> Confirm(int matchId, [FromBody] ConfirmMatchDto dto) =>
        Execute(() => results.Confirm(matchId, UserId, dto.ProposalId));

    [HttpPost("{matchId}/reject")]
    public Task<IActionResult> Reject(int matchId, [FromBody] RejectMatchDto dto) =>
        Execute(() => results.Reject(matchId, UserId, dto));

    private async Task<IActionResult> Execute(Func<Task<MatchResultOutcome>> operation)
    {
        try { return Ok(await operation()); }
        catch (MatchResultException exception)
        {
            return StatusCode(exception.StatusCode, new { message = exception.Message });
        }
    }

    [HttpGet("{matchId}")]
    public async Task<IActionResult> GetMatch(int matchId)
    {
        var match = await db.Matches.AsNoTracking().Include(m => m.Player1)
            .Include(m => m.Player2).Include(m => m.Winner)
            .SingleOrDefaultAsync(m => m.MatchId == matchId);
        return match == null ? NotFound() : Ok(MatchResponseDto.FromMatch(match));
    }
}
