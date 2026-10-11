using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using VaultBackend.Data;
using VaultBackend.DTOs;
using VaultBackend.Models;
using VaultBackend.Services;

namespace VaultBackend.Controllers
{
    [ApiController]
    [Route("api/disputes")]
    [Authorize]
    public class DisputeController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly MatchResultService _results;
        public DisputeController(AppDbContext db, MatchResultService results) { _db = db; _results = results; }

        [HttpPost]
        public async Task<IActionResult> FileDispute([FromBody] CreateDisputeDto dto)
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            try
            {
                var outcome = await _results.FileDispute(userId, dto);
                return StatusCode(201, outcome);
            }
            catch (MatchResultException exception)
            {
                return StatusCode(exception.StatusCode, new { message = exception.Message });
            }
        }

        [HttpGet]
        [Authorize(Roles = "Organizer,Admin")]
        public async Task<IActionResult> GetAll()
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);

            var query = _db.Disputes
                .Include(d => d.FiledBy)
                .Include(d => d.Match)
                    .ThenInclude(m => m.Bracket)
                    .ThenInclude(b => b.Tournament)
                .AsQueryable();

            if (!User.IsInRole("Admin"))
                query = query.Where(d => d.Match.Bracket.Tournament.OrganizerId == userId);

            var disputes = await query
                .OrderByDescending(d => d.CreatedAt)
                .Select(d => new DisputeResponseDto
                {
                    Player1Id = d.Match.Player1Id,
                    Player1Name = d.Match.Player1 == null ? null : d.Match.Player1.Username,
                    Player2Id = d.Match.Player2Id,
                    Player2Name = d.Match.Player2 == null ? null : d.Match.Player2.Username,
                    ResolvedByUserId = d.ResolvedByUserId,
                    DisputeId = d.DisputeId,
                    MatchId = d.MatchId,
                    FiledByUserId = d.FiledByUserId,
                    FiledByUsername = d.FiledBy.Username,
                    Reason = d.Reason,
                    EvidenceUrl = d.EvidenceUrl,
                    Status = d.Status.ToString(),
                    Resolution = d.Resolution,
                    CreatedAt = d.CreatedAt,
                    ResolvedAt = d.ResolvedAt
                })
                .ToListAsync();

            return Ok(disputes);
        }

        [HttpPut("{disputeId}/resolve")]
        [Authorize(Roles = "Organizer,Admin")]
        public async Task<IActionResult> ResolveDispute(int disputeId, [FromBody] ResolveDisputeDto dto)
        {
            var userId = int.Parse(User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
            try
            {
                return Ok(await _results.Resolve(disputeId, userId,
                    User.IsInRole("Organizer"), User.IsInRole("Admin"), dto));
            }
            catch (MatchResultException exception)
            {
                return StatusCode(exception.StatusCode, new { message = exception.Message });
            }
        }
    }
}
