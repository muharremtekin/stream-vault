using System.Net;
using System.Net.Http.Json;
using UserService.Api.Controllers;
using UserService.Application.DTOs;
using UserService.Domain.Enums;
using Xunit;

namespace UserService.IntegrationTests;

public class ProfileControllerTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public ProfileControllerTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetUserProfiles_ForAnotherUser_ReturnsNotFound()
    {
        // Arrange
        var (owner, ownerId) = await _factory.CreateClientForNewUserAsync();
        await CreateProfileAsync(owner);
        var (other, _) = await _factory.CreateClientForNewUserAsync();

        // Act
        var response = await other.GetAsync($"/api/profile/user/{ownerId}");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task UpdateProfile_WithOwnProfile_ReturnsOk()
    {
        // Arrange
        var (client, userId) = await _factory.CreateClientForNewUserAsync();
        var profile = await CreateProfileAsync(client);

        // Act
        var response = await client.PutAsJsonAsync(
            $"/api/profile/{profile.Id}",
            new UpdateProfileRequest("Renamed", ProfileIcon.Cat, IsKids: true));

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var saved = Assert.Single(await GetProfilesAsync(client, userId), p => p.Id == profile.Id);
        Assert.Equal("Renamed", saved.Name);
        Assert.Equal("cat", saved.Icon);
        Assert.True(saved.IsKids);
    }

    [Fact]
    public async Task DeleteProfile_OfAnotherUser_ReturnsNotFound()
    {
        // Arrange
        var (owner, ownerId) = await _factory.CreateClientForNewUserAsync();
        var profile = await CreateProfileAsync(owner);
        var (other, _) = await _factory.CreateClientForNewUserAsync();

        // Act
        var response = await other.DeleteAsync($"/api/profile/{profile.Id}");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains(await GetProfilesAsync(owner, ownerId), p => p.Id == profile.Id);
    }

    private static async Task<ProfileDto> CreateProfileAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync(
            "/api/profile", new CreateProfileRequest("Original", ProfileIcon.Smile, IsKids: false));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<ProfileDto>())!;
    }

    private static async Task<List<ProfileDto>> GetProfilesAsync(HttpClient client, Guid userId)
        => (await client.GetFromJsonAsync<List<ProfileDto>>($"/api/profile/user/{userId}"))!;
}
