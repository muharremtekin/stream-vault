using MediatR;
using UserService.Application.Interfaces;
using UserService.Domain.Exceptions;

namespace UserService.Application.Commands.DeleteProfile;

public class DeleteProfileHandler : IRequestHandler<DeleteProfileCommand>
{
    private readonly IProfileRepository _profileRepository;

    public DeleteProfileHandler(IProfileRepository profileRepository)
    {
        _profileRepository = profileRepository;
    }

    public async Task Handle(DeleteProfileCommand request, CancellationToken cancellationToken)
    {
        var profile = await _profileRepository.GetByIdAsync(request.ProfileId, cancellationToken);
        if (profile is null || profile.UserId != request.UserId)
        {
            throw new ProfileNotFoundException(request.ProfileId);
        }

        await _profileRepository.DeleteAsync(request.ProfileId, cancellationToken);
    }
}
