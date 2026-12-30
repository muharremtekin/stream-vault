using MediatR;
using UserService.Application.DTOs;
using UserService.Domain.Enums;

namespace UserService.Application.Commands.UpdateProfile;

public record UpdateProfileCommand(
    Guid UserId,
    Guid ProfileId,
    string Name,
    ProfileIcon Icon,
    bool IsKids
) : IRequest<ProfileDto>;
