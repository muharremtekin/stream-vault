using MediatR;
using UserService.Application.Interfaces;

namespace UserService.Application.Commands.LogoutUser;

public class LogoutUserHandler : IRequestHandler<LogoutUserCommand>
{
    private readonly ITokenService _tokenService;

    public LogoutUserHandler(ITokenService tokenService)
    {
        _tokenService = tokenService;
    }

    public async Task Handle(LogoutUserCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.RefreshToken))
        {
            return;
        }

        await _tokenService.ConsumeRefreshTokenAsync(request.RefreshToken, cancellationToken);
    }
}
