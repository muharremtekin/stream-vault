using System.Net;
using System.Net.Http.Json;
using UserService.Api.Controllers;
using UserService.Application.DTOs;
using UserService.Domain.Enums;
using Xunit;

namespace UserService.IntegrationTests;

public class WatchlistControllerTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public WatchlistControllerTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RemoveFromWatchlist_OfAnotherUser_ReturnsNotFound()
    {
        // Arrange
        var (owner, _) = await _factory.CreateClientForNewUserAsync();
        var profileResponse = await owner.PostAsJsonAsync(
            "/api/profile", new CreateProfileRequest("Owner", ProfileIcon.Smile, IsKids: false));
        var profile = await profileResponse.Content.ReadFromJsonAsync<ProfileDto>();

        var addResponse = await owner.PostAsJsonAsync(
            "/api/watchlist",
            new AddToWatchlistRequest(profile!.Id, "content-1", ContentType.Movie));
        Assert.Equal(HttpStatusCode.Created, addResponse.StatusCode);
        var item = await addResponse.Content.ReadFromJsonAsync<WatchlistItemDto>();

        var (other, _) = await _factory.CreateClientForNewUserAsync();

        // Act
        var response = await other.DeleteAsync($"/api/watchlist/{item!.Id}");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var remaining = await owner.GetFromJsonAsync<List<WatchlistItemDto>>(
            $"/api/watchlist/profile/{profile.Id}");
        Assert.Contains(remaining!, i => i.Id == item.Id);
    }
}
