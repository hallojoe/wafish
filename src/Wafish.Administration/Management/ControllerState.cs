using Wafish.Runtime.Management;
namespace Wafish.Administration.Management;

/// <summary>
/// Represents an enrolled gateway and the configuration reported by that gateway.
/// </summary>
/// <param name="Id">The ID included in this controller gateway.</param>
/// <param name="Group">The group included in this controller gateway.</param>
/// <param name="Certificates">The certificates included in this controller gateway.</param>
/// <param name="Revoked">The revoked included in this controller gateway.</param>
/// <param name="Desired">The desired included in this controller gateway.</param>
/// <param name="Downloaded">The downloaded included in this controller gateway.</param>
/// <param name="Active">The active included in this controller gateway.</param>
/// <param name="Seen">The optional seen for this operation.</param>
/// <param name="Outcome">The outcome included in this controller gateway.</param>
/// <param name="Observation">The observation included in this controller gateway.</param>
public sealed record ControllerGateway(string Id, string Group, string[] Certificates, bool Revoked, long Desired = 0,
    long Downloaded = 0, long Active = 0, DateTimeOffset? Seen = null, string Outcome = "waiting", long Observation = 0);
/// <summary>
/// Groups enrolled gateways that receive a common configuration.
/// </summary>
/// <param name="Id">The ID included in this controller group.</param>
/// <param name="Revision">The revision included in this controller group.</param>
/// <param name="Revisions">The revisions included in this controller group.</param>
public sealed record ControllerGroup(string Id, long Revision, ManagedRevision[] Revisions);
/// <summary>
/// Holds the control plane data used to track gateways, groups, and rollouts.
/// </summary>
/// <param name="Revision">The revision included in this controller state.</param>
/// <param name="Gateways">The gateways included in this controller state.</param>
/// <param name="Groups">The groups included in this controller state.</param>
public sealed record ControllerState(long Revision, ControllerGateway[] Gateways, ControllerGroup[] Groups);
/// <summary>
/// Carries the input needed to enroll a gateway with the controller.
/// </summary>
/// <param name="ExpectedRevision">The revision the caller expects before applying the update.</param>
/// <param name="Id">The ID included in this controller enrollment.</param>
/// <param name="Group">The group included in this controller enrollment.</param>
/// <param name="Certificates">The certificates included in this controller enrollment.</param>
/// <param name="Revoked">The revoked included in this controller enrollment.</param>
public sealed record ControllerEnrollment(long ExpectedRevision, string Id, string Group, string[] Certificates, bool Revoked);
/// <summary>
/// Carries the configuration that the controller should publish.
/// </summary>
/// <param name="ExpectedRevision">The revision the caller expects before applying the update.</param>
/// <param name="Group">The group included in this controller publish.</param>
/// <param name="Configuration">The configuration included in this controller publish.</param>
/// <param name="Targets">The targets included in this controller publish.</param>
public sealed record ControllerPublish(long ExpectedRevision, string Group, ManagedConfiguration Configuration, string[] Targets);
/// <summary>
/// Tracks delivery of a published configuration to enrolled gateways.
/// </summary>
/// <param name="ExpectedRevision">The revision the caller expects before applying the update.</param>
/// <param name="Group">The group included in this controller rollout.</param>
/// <param name="Revision">The revision included in this controller rollout.</param>
/// <param name="Targets">The targets included in this controller rollout.</param>
public sealed record ControllerRollout(long ExpectedRevision, string Group, long Revision, string[] Targets);
