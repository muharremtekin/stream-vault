namespace UserService.Domain.Exceptions;

public class ProfileNotFoundException : Exception
{
    public ProfileNotFoundException()
        : base("Profile was not found.")
    {
    }

    public ProfileNotFoundException(Guid profileId)
        : base($"Profile with ID '{profileId}' was not found.")
    {
        ProfileId = profileId;
    }

    public ProfileNotFoundException(string message)
        : base(message)
    {
    }

    public ProfileNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public Guid? ProfileId { get; }
}
