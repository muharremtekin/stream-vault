using Grpc.Core;
using Moq;
using StreamVault.Proto.User.V1;
using UserService.Api.Grpc;
using UserService.Application.DTOs;
using UserService.Application.Interfaces;
using UserService.Domain.Enums;
using Xunit;

namespace UserService.UnitTests.Grpc;

public class UserGrpcServiceTests
{
    private readonly Mock<IUserRepository> _repository = new();

    private Task<GetUserResponse> GetUser(string userId) =>
        new UserGrpcService(_repository.Object)
            .GetUser(new GetUserRequest { UserId = userId }, Mock.Of<ServerCallContext>());

    [Fact]
    public async Task GetUser_WithExistingUser_ReturnsEmail()
    {
        var user = new UserReadModel
        {
            Id = Guid.NewGuid(),
            Email = "viewer@example.com",
            Role = SubscriptionTier.Premium,
            ProfileCount = 2
        };
        _repository
            .Setup(r => r.GetSummaryByIdAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var response = await GetUser(user.Id.ToString());

        Assert.Equal(user.Id.ToString(), response.Id);
        Assert.Equal("viewer@example.com", response.Email);
        Assert.Equal("Premium", response.Role);
        Assert.Equal(2, response.ProfileCount);
    }

    [Fact]
    public async Task GetUser_WithUnknownId_ThrowsNotFound()
    {
        var exception = await Assert.ThrowsAsync<RpcException>(() => GetUser(Guid.NewGuid().ToString()));

        Assert.Equal(StatusCode.NotFound, exception.StatusCode);
    }

    [Fact]
    public async Task GetUser_WithMalformedId_ThrowsInvalidArgument()
    {
        var exception = await Assert.ThrowsAsync<RpcException>(() => GetUser("not-a-guid"));

        Assert.Equal(StatusCode.InvalidArgument, exception.StatusCode);
    }
}
