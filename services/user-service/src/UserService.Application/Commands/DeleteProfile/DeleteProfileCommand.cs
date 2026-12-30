using MediatR;

namespace UserService.Application.Commands.DeleteProfile;

public record DeleteProfileCommand(Guid UserId, Guid ProfileId) : IRequest;
