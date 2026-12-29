using Moq;
using UserService.Application.Commands.DeleteProfile;
using UserService.Application.Interfaces;
using UserService.Domain.Entities;
using UserService.Domain.Exceptions;
using Xunit;

namespace UserService.UnitTests.Commands;

public class DeleteProfileHandlerTests
{
    [Fact]
    public async Task DeleteProfile_OfAnotherUser_ThrowsProfileNotFound()
    {
        var profile = new Profile { UserId = Guid.NewGuid() };
        var repository = new Mock<IProfileRepository>();
        repository
            .Setup(r => r.GetByIdAsync(profile.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(profile);
        var handler = new DeleteProfileHandler(repository.Object);
        var command = new DeleteProfileCommand(Guid.NewGuid(), profile.Id);

        await Assert.ThrowsAsync<ProfileNotFoundException>(
            () => handler.Handle(command, CancellationToken.None));

        repository.Verify(
            r => r.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
