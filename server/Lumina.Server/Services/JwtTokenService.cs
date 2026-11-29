using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Lumina.Server.Models;
using Microsoft.IdentityModel.Tokens;

namespace Lumina.Server.Services;

public class JwtTokenService(string secret)
{
    public string CreateToken(User user)
    {
        Claim[] claims =
        [
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username),
            new("displayName", user.DisplayName),
            new(ClaimTypes.Role, user.IsAdmin ? "Admin" : "User")
        ];

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: "Lumina.Server",
            audience: "Lumina.Client",
            claims: claims,
            expires: DateTime.UtcNow.AddDays(30),
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
