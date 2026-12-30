using Moq;
using UserService.Application.Commands.RemoveFromWatchlist;
using UserService.Application.Interfaces;
using UserService.Domain.Entities;
using UserService.Domain.Exceptions;
using Xunit;

namespace UserService.UnitTests.Commands;

public class RemoveFromWatchlistHandlerTests
{
    [Fact]
    public async Task RemoveFromWatchlist_OfAnotherUser_ThrowsProfileNotFound()
    {
        var item = new WatchlistItem { ProfileId = Guid.NewGuid() };
        var watchlistRepository = new Mock<IWatchlistRepository>();
        watchlistRepository
            .Setup(r => r.GetByIdAsync(item.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(item);
        // The caller owns no profile, so the ownership lookup returns false.
        var profileRepository = new Mock<IProfileRepository>();
        var handler = new RemoveFromWatchlistHandler(watchlistRepository.Object, profileRepository.Object);
        var command = new RemoveFromWatchlistCommand(Guid.NewGuid(), item.Id);

        await Assert.ThrowsAsync<ProfileNotFoundException>(
            () => handler.Handle(command, CancellationToken.None));

        watchlistRepository.Verify(
            r => r.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
