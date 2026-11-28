using Wafish.Runtime.Management;
namespace Wafish.Administration.Management;

public sealed record ControllerGateway(string Id, string Group, string[] Certificates, bool Revoked, long Desired = 0,
    long Downloaded = 0, long Active = 0, DateTimeOffset? Seen = null, string Outcome = "waiting", long Observation = 0);
public sealed record ControllerGroup(string Id, long Revision, ManagedRevision[] Revisions);
public sealed record ControllerState(long Revision, ControllerGateway[] Gateways, ControllerGroup[] Groups);
public sealed record ControllerEnrollment(long ExpectedRevision, string Id, string Group, string[] Certificates, bool Revoked);
public sealed record ControllerPublish(long ExpectedRevision, string Group, ManagedConfiguration Configuration, string[] Targets);
public sealed record ControllerRollout(long ExpectedRevision, string Group, long Revision, string[] Targets);
