# Wafish.Ingress.Administration (prototype)

An explicitly mapped ASP.NET Core administration surface for the native ingress adapter. Not automatically registered by AddWafish or MapWafishAdministration, and not a public NuGet package.

A trusted host registers one singleton GatewayIngressSynchronizer with its chosen compiler, deployment target, approved exact hosts and proxy origin. Call MapWafishIngressAdministration on the administration pipeline only. The current integration requires explicit Split deployment mode with built-in middleware, a dedicated 127.0.0.1 HTTP Proxy endpoint, a different Admin or Dashboard endpoint, and enabled dashboard authentication.

Endpoints under the existing dashboard prefix:

- GET /api/ingress/status (Read)
- GET /api/ingress/preview (Read)
- POST /api/ingress/synchronize/{revision} (ConfigurationWrite and CredentialManagement)

Synchronization is revision-bound and audited. An observed result is provider-configuration evidence, not proof of traffic health or rollback. The caller cannot supply provider addresses, raw native configuration, or arbitrary destinations. The preview always points approved hosts back through Wafish, never directly to application clusters. Configure forwarded headers, trusted proxies, TLS and external endpoint reachability before production use.

This API is explicitly wired into the development-only IngressGateway SampleGateway profile. React UI and automatic configuration reconciliation remain open. The local smoke profile still uses disposable fixtures. Direct routing of existing gateway routes remains intentionally disabled until the security ownership and activation model is implemented.

The synchronization URL revision is the current gateway snapshot version. Returned desired and observed revisions are independent native deployment sequence numbers. Refresh the preview after a gateway restart. The current API is explicit and does not automatically redeploy on configuration publication.

The authenticated console capabilities endpoint advertises nativeIngress only when the status endpoint is mapped on a standalone gateway. The React Configuration → Native ingress workspace displays provider identity, deployment evidence and the desired hostname projection. Synchronization is explicit, uses the reviewed snapshot revision, and refreshes after a conflict or failure. It does not expose raw provider credentials or allow changing provider ownership. Existing YARP installations do not show this workspace.

Managed application selection is optional. When enabled, GET /api/ingress/applications returns the host-approved catalog and enabled identifiers; PUT accepts `{ "expectedRevision": 0, "enabledIds": ["direct-fixture"] }`. Saving is a desired-state change only. Preview reports selectionRevision; POST synchronize/{revision}?selectionRevision=N requires both matching revisions. Disabled applications keep their reserved hostname. Automatic reconciliation is disabled in this mode. The API does not accept new hosts or destinations.

The React workspace includes a host-approved application selection panel when managesApplications is reported. It saves desired identifiers without deploying, preserves a conflicting draft, and synchronizes using both preview revisions.
