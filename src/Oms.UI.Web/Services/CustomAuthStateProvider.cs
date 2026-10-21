using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Oms.Application.DTOs.Auth;

namespace Oms.UI.Web.Services;

public class CustomAuthStateProvider : AuthenticationStateProvider
{
    private ClaimsPrincipal _currentUser = new(new ClaimsIdentity());
    private string? _currentToken;
    private AuthResponseDto? _authResponse;

    public string? CurrentToken => _currentToken;
    public AuthResponseDto? CurrentUserDto => _authResponse;

    public override Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        return Task.FromResult(new AuthenticationState(_currentUser));
    }

    public void MarkUserAsAuthenticated(AuthResponseDto auth)
    {
        _currentToken = auth.Token;
        _authResponse = auth;

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, auth.UserId.ToString()),
            new(ClaimTypes.Email, auth.Email),
            new(ClaimTypes.Name, auth.FullName),
            new(ClaimTypes.Role, auth.Role),
            new("sub", auth.UserId.ToString())
        };

        var identity = new ClaimsIdentity(claims, "jwt");
        _currentUser = new ClaimsPrincipal(identity);

        NotifyAuthenticationStateChanged(Task.FromResult(new AuthenticationState(_currentUser)));
    }

    public void MarkUserAsLoggedOut()
    {
        _currentToken = null;
        _authResponse = null;
        _currentUser = new ClaimsPrincipal(new ClaimsIdentity());

        NotifyAuthenticationStateChanged(Task.FromResult(new AuthenticationState(_currentUser)));
    }
}
