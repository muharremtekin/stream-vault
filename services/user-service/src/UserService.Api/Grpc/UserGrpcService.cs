using Grpc.Core;
using StreamVault.Proto.User.V1;
using UserService.Application.Interfaces;
using UserGrpc = StreamVault.Proto.User.V1.UserService;

namespace UserService.Api.Grpc;

// ValidateToken stays unimplemented: every service validates tokens itself.
public class UserGrpcService : UserGrpc.UserServiceBase
{
    private readonly IUserRepository _userRepository;

    public UserGrpcService(IUserRepository userRepository)
    {
        _userRepository = userRepository;
    }

    public override async Task<GetUserResponse> GetUser(GetUserRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.UserId, out var userId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "user_id must be a GUID."));
        }

        var user = await _userRepository.GetSummaryByIdAsync(userId, context.CancellationToken)
            ?? throw new RpcException(new Status(StatusCode.NotFound, "User not found."));

        return new GetUserResponse
        {
            Id = user.Id.ToString(),
            Email = user.Email,
            Role = user.Role.ToString(),
            ProfileCount = user.ProfileCount
        };
    }
}
