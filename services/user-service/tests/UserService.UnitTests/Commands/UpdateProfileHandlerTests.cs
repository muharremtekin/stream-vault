using Moq;
using UserService.Application.Commands.UpdateProfile;
using UserService.Application.Interfaces;
using UserService.Domain.Entities;
using UserService.Domain.Enums;
using UserService.Domain.Exceptions;
using Xunit;

namespace UserService.UnitTests.Commands;

public class UpdateProfileHandlerTests
{
    [Fact]
    public async Task UpdateProfile_OfAnotherUser_ThrowsProfileNotFound()
    {
        var profile = new Profile { UserId = Guid.NewGuid() };
        var repository = new Mock<IProfileRepository>();
        repository
            .Setup(r => r.GetByIdAsync(profile.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(profile);
        var handler = new UpdateProfileHandler(repository.Object, new UpdateProfileValidator());
        var command = new UpdateProfileCommand(Guid.NewGuid(), profile.Id, "Name", ProfileIcon.Cat, false);

        await Assert.ThrowsAsync<ProfileNotFoundException>(
            () => handler.Handle(command, CancellationToken.None));

        repository.Verify(
            r => r.UpdateAsync(It.IsAny<Profile>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
