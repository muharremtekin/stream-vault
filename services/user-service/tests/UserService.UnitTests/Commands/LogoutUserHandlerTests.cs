using Moq;
using UserService.Application.Commands.LogoutUser;
using UserService.Application.Interfaces;
using Xunit;

namespace UserService.UnitTests.Commands;

public class LogoutUserHandlerTests
{
    private readonly Mock<ITokenService> _tokenServiceMock = new();

    [Fact]
    public async Task Handle_WithToken_RevokesIt()
    {
        await new LogoutUserHandler(_tokenServiceMock.Object)
            .Handle(new LogoutUserCommand("refresh-token"), CancellationToken.None);

        _tokenServiceMock.Verify(
            t => t.ConsumeRefreshTokenAsync("refresh-token", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Handle_WithoutToken_DoesNothing(string? token)
    {
        await new LogoutUserHandler(_tokenServiceMock.Object)
            .Handle(new LogoutUserCommand(token), CancellationToken.None);

        _tokenServiceMock.VerifyNoOtherCalls();
    }
}
