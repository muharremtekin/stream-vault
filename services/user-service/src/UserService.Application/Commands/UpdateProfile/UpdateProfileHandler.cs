using MediatR;
using UserService.Application.DTOs;
using UserService.Application.Interfaces;
using UserService.Domain.Exceptions;

namespace UserService.Application.Commands.UpdateProfile;

public class UpdateProfileHandler : IRequestHandler<UpdateProfileCommand, ProfileDto>
{
    private readonly IProfileRepository _profileRepository;

    public UpdateProfileHandler(IProfileRepository profileRepository)
    {
        _profileRepository = profileRepository;
    }

    public async Task<ProfileDto> Handle(UpdateProfileCommand request, CancellationToken cancellationToken)
    {
        var profile = await _profileRepository.GetByIdAsync(request.ProfileId, cancellationToken);
        if (profile is null || profile.UserId != request.UserId)
        {
            throw new ProfileNotFoundException(request.ProfileId);
        }

        profile.Name = request.Name;
        profile.Icon = request.Icon;
        profile.IsKids = request.IsKids;

        await _profileRepository.UpdateAsync(profile, cancellationToken);

        return new ProfileDto
        {
            Id = profile.Id,
            Name = profile.Name,
            Icon = profile.Icon.ToString().ToLowerInvariant(),
            IsKids = profile.IsKids
        };
    }
}
