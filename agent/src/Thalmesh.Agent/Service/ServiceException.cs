namespace Thalmesh.Agent.Host.Service;

/// <summary>A service command failed; the message says what the system reported.</summary>
public sealed class ServiceException(string message) : Exception(message);
