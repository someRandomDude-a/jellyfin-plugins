namespace AccountHub.Api;

// Startup registration, not authorization or provider readiness.
public interface IManagerModules
{
    bool IsRegistered(Guid module);
}
