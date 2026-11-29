using System.Security.Claims;
using Lumina.Server.Data;
using Lumina.Server.DTOs;
using Lumina.Server.Extensions;
using Lumina.Server.Models;
using Lumina.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lumina.Server.Controllers;

[ApiController]
[Route("api/v1/auth")]
public class AuthController(LuminaDbContext db, JwtTokenService jwt, SettingsService settings) : ControllerBase
{
    [HttpGet("status")]
    public async Task<ActionResult<AuthStatusResponse>> GetStatus()
    {
        var users = await db.Users.OrderBy(u => u.CreatedAt).ToListAsync();
        var cfg = await settings.GetSettingsAsync();
        return Ok(new AuthStatusResponse(
            NeedsSetup: users.Count == 0,
            ServerName: cfg.ServerName,
            Profiles: [.. users.Select(u => u.ToProfileSummary())]));
    }

    [HttpPost("setup")]
    public async Task<ActionResult<AuthResponse>> Setup([FromBody] SetupRequest req)
    {
        if (await db.Users.AnyAsync())
            return Conflict(new { error = "Server is already configured." });

        if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrWhiteSpace(req.Password))
            return BadRequest(new { error = "Username and password are required." });

        if (!string.IsNullOrWhiteSpace(req.ServerName))
            await settings.UpdateSettingsAsync(new UpdateSettingsRequest(req.ServerName, null, null, null, null, null, null, null));

        var user = new User
        {
            Username = req.Username.Trim().ToLowerInvariant(),
            DisplayName = string.IsNullOrWhiteSpace(req.DisplayName) ? req.Username.Trim() : req.DisplayName.Trim(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password),
            IsAdmin = true,
            AvatarColor = "#6366f1"
        };

        db.Users.Add(user);
        await db.SaveChangesAsync();

        return Ok(new AuthResponse(jwt.CreateToken(user), user.ToDto()));
    }

    [HttpPost("login")]
    public async Task<ActionResult<AuthResponse>> Login([FromBody] LoginRequest req)
    {
        var normalized = req.Username.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Username == normalized);
        if (user is null || !BCrypt.Net.BCrypt.Verify(req.Password, user.PasswordHash))
            return Unauthorized(new { error = "Invalid username or password." });

        return Ok(new AuthResponse(jwt.CreateToken(user), user.ToDto()));
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<UserDto>> Me()
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();
        var user = await db.Users.FindAsync(userId);
        return user is null ? Unauthorized() : Ok(user.ToDto());
    }

    [Authorize]
    [HttpPatch("me")]
    public async Task<ActionResult<UserDto>> UpdateMe([FromBody] UpdateProfileRequest req)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return Unauthorized();
        var user = await db.Users.FindAsync(userId);
        if (user is null) return Unauthorized();

        if (!string.IsNullOrWhiteSpace(req.DisplayName))
            user.DisplayName = req.DisplayName.Trim();
        if (!string.IsNullOrWhiteSpace(req.AvatarColor))
            user.AvatarColor = req.AvatarColor.Trim();

        if (!string.IsNullOrWhiteSpace(req.NewPassword))
        {
            if (string.IsNullOrWhiteSpace(req.CurrentPassword) || !BCrypt.Net.BCrypt.Verify(req.CurrentPassword, user.PasswordHash))
                return BadRequest(new { error = "Current password is incorrect." });
            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.NewPassword);
        }

        await db.SaveChangesAsync();
        return Ok(user.ToDto());
    }

    [Authorize(Roles = "Admin")]
    [HttpGet("users")]
    public async Task<ActionResult<List<UserDto>>> ListUsers()
    {
        var users = await db.Users.OrderBy(u => u.CreatedAt).ToListAsync();
        return Ok(users.Select(u => u.ToDto()).ToList());
    }

    [Authorize(Roles = "Admin")]
    [HttpPost("users")]
    public async Task<ActionResult<UserDto>> CreateUser([FromBody] CreateUserRequest req)
    {
        var normalized = req.Username.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(normalized) || string.IsNullOrWhiteSpace(req.Password))
            return BadRequest(new { error = "Username and password are required." });

        if (await db.Users.AnyAsync(u => u.Username == normalized))
            return Conflict(new { error = "Username already exists." });

        var user = new User
        {
            Username = normalized,
            DisplayName = string.IsNullOrWhiteSpace(req.DisplayName) ? req.Username.Trim() : req.DisplayName.Trim(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password),
            IsAdmin = req.IsAdmin,
            AvatarColor = string.IsNullOrWhiteSpace(req.AvatarColor) ? "#10b981" : req.AvatarColor
        };

        db.Users.Add(user);
        await db.SaveChangesAsync();
        return Ok(user.ToDto());
    }

    [Authorize(Roles = "Admin")]
    [HttpDelete("users/{id:guid}")]
    public async Task<IActionResult> DeleteUser(Guid id)
    {
        if (Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var cid) && cid == id)
            return BadRequest(new { error = "Cannot delete your own account." });

        var user = await db.Users.FindAsync(id);
        if (user is null) return NotFound();
        db.Users.Remove(user);
        await db.SaveChangesAsync();
        return NoContent();
    }
}
