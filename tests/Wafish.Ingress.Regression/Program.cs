using System.Text.Json.Nodes;
using System.Collections.Immutable;
using Wafish.Ingress;
using Wafish.Ingress.Adapter;
using Wafish.Ingress.Administration;
using Wafish.Dashboard.Infrastructure.Deployment;
using Wafish.Services;
using Yarp.ReverseProxy.Configuration;

if (args.Contains("--live", StringComparer.Ordinal))
{
    await LiveIngressChecks.RunAsync();
    return;
}

if (args.Length == 2 && args[0] == "--acme-static")
{
    await LiveIngressChecks.WriteAcmeTraefikStartupAsync(args[1]);
    return;
}
if (args.Length == 1 && args[0] is "--acme" or "--acme-restart")
{
    await LiveIngressChecks.RunAcmeAsync(args[0] == "--acme-restart");
    return;
}

var route = new IngressRoute("website", "site.dev.localhost", [new Uri("http://backend-one:5001"), new Uri("http://backend-two")]);
var config = new IngressConfiguration(1, [route]);
var caddy = new CaddyIngressCompiler(internalTls: true);
var traefik = new TraefikIngressCompiler(certificateResolver: "example");
foreach (IIngressCompiler compiler in new IIngressCompiler[] { caddy, traefik })
{
    var result = compiler.Compile(config);
    Require(result.ToJsonString().Contains(route.Host), $"{compiler.Name}: hostname");
    Require(result.ToJsonString().Contains("backend-one"), $"{compiler.Name}: first destination");
    Require(result.ToJsonString().Contains("backend-two"), $"{compiler.Name}: second destination");
    Reject(() => compiler.Compile(config with { Routes = [route, route with { Id = "another" }] }));
    Reject(() => compiler.Compile(config with { Routes = [route with { Destinations = [] }] }));
    Reject(() => compiler.Compile(config with { Routes = [route with { Destinations = [new Uri("https://backend-one")] }] }));
    Reject(() => compiler.Compile(config with { Routes = [route with { Host = "*.dev.localhost" }] }));
    Reject(() => compiler.Compile(config with { Routes = [route with { Destinations = [new Uri("http://backend-one/private")] }] }));
}
var caddyConfig = caddy.Compile(config);
var upstreams = caddyConfig["apps"]!["http"]!["servers"]!["wafish"]!["routes"]![0]!["handle"]![0]!["upstreams"]!;
Require(upstreams[1]!["dial"]!.GetValue<string>() == "backend-two:80", "Caddy: explicit default port");
var checkedRoute = route with { HealthCheck = new IngressHealthCheck("/health", 5, 2, 204) };
var checkedConfig = config with { Routes = [checkedRoute] };
var caddyHealth = caddy.Compile(checkedConfig)["apps"]!["http"]!["servers"]!["wafish"]!["routes"]![0]!["handle"]![0]!["health_checks"]!["active"]!;
Require(caddyHealth["expect_status"]!.GetValue<int>() == 204 && caddyHealth["interval"]!.GetValue<string>() == "5s", "Caddy: active health check");
var traefikHealth = traefik.Compile(checkedConfig)["http"]!["services"]!["wafish-website"]!["loadBalancer"]!["healthCheck"]!;
Require(traefikHealth["status"]!.GetValue<int>() == 204 && !traefikHealth["followRedirects"]!.GetValue<bool>(), "Traefik: exact health status and no redirects");
foreach (IIngressCompiler compiler in new IIngressCompiler[] { caddy, traefik })
{
    Reject(() => compiler.Compile(checkedConfig with { Routes = [checkedRoute with { HealthCheck = new IngressHealthCheck("//bad") }] }));
    Reject(() => compiler.Compile(checkedConfig with { Routes = [checkedRoute with { HealthCheck = new IngressHealthCheck("/health", 2, 2) }] }));
    Reject(() => compiler.Compile(checkedConfig with { Routes = [checkedRoute with { ExecutionMode = IngressExecutionMode.WafishInline }] }));
    Reject(() => compiler.Compile(checkedConfig with { Routes = [checkedRoute with { LoadBalancing = (IngressLoadBalancingPolicy)99 }] }));
}
var localCaddy = new CaddyIngressCompiler("127.0.0.1:17019", internalTls: true, httpsPort: 17443, loopbackOnly: true).Compile(config);
Require(localCaddy["apps"]!["http"]!["https_port"]!.GetValue<int>() == 17443, "Caddy: custom HTTPS port");
Require(localCaddy["apps"]!["http"]!["servers"]!["wafish"]!["listen"]![0]!.GetValue<string>() == "127.0.0.1:17443", "Caddy: loopback listener");
Require(!localCaddy["apps"]!["pki"]!["certificate_authorities"]!["local"]!["install_trust"]!.GetValue<bool>(), "Caddy: no system trust mutation");
var traefikConfig = traefik.Compile(config);
Require(traefikConfig["http"]!["routers"]!["wafish-website"]!["tls"]!["certResolver"]!.GetValue<string>() == "example", "Traefik: resolver");
Require(traefikConfig["http"]!["routers"]!["wafish-website"]!["rule"]!.GetValue<string>() == "Host(`site.dev.localhost`)", "Traefik: host rule");
var certificate = new IngressFileCertificate(route.Host, "/certs/v1/site.pem", "/certs/v1/site-key.pem");
var fileConfig = config with { FileCertificates = [certificate] };
var fileCaddy = new CaddyIngressCompiler();
var fileTraefik = new TraefikIngressCompiler();
var caddyFiles = fileCaddy.Compile(fileConfig);
Require(caddyFiles["apps"]!["tls"]!["certificates"]!["load_files"]![0]!["certificate"]!.GetValue<string>() == certificate.CertificatePath &&
    caddyFiles["apps"]!["http"]!["servers"]!["wafish"]!["automatic_https"]!["disable"]!.GetValue<bool>(),
    "Caddy: explicit certificate files and disabled automatic HTTPS");
var traefikFiles = fileTraefik.Compile(fileConfig);
Require(traefikFiles["tls"]!["certificates"]![0]!["keyFile"]!.GetValue<string>() == certificate.KeyPath &&
    traefikFiles["tls"]!["options"]!["default"]!["sniStrict"]!.GetValue<bool>(),
    "Traefik: explicit certificate files and strict SNI");
Reject(() => caddy.Compile(fileConfig));
Reject(() => traefik.Compile(fileConfig));
foreach (IIngressCompiler compiler in new IIngressCompiler[] { fileCaddy, fileTraefik })
{
    Reject(() => compiler.Compile(fileConfig with { FileCertificates = [] }));
    Reject(() => compiler.Compile(fileConfig with { FileCertificates = [certificate, certificate] }));
    Reject(() => compiler.Compile(fileConfig with { FileCertificates = [certificate with { Host = "unknown.dev.localhost" }] }));
    Reject(() => compiler.Compile(fileConfig with { FileCertificates = [certificate with { KeyPath = "site-key.pem" }] }));
    Reject(() => compiler.Compile(fileConfig with { FileCertificates = [certificate with { KeyPath = "/certs/../site-key.pem" }] }));
    Reject(() => compiler.Compile(fileConfig with { FileCertificates = [certificate with { KeyPath = certificate.CertificatePath }] }));
    Reject(() => compiler.Compile(fileConfig with { Routes = [] }));
    var rotation = fileConfig with { FileCertificates = [certificate with { CertificatePath = "/certs/v2/site.pem", KeyPath = "/certs/v2/site-key.pem" }] };
    Require(!JsonNode.DeepEquals(compiler.Compile(fileConfig), compiler.Compile(rotation)), "Certificate rotation changes native configuration");
    Require(compiler.Compile(fileConfig with { Routes = [], FileCertificates = [] }) is not null, "Empty file-certificate deployment compiles");
}
var acmeHost = "site.example.test";
var acmeDirectory = new Uri("https://ca.example.test/acme/directory");
var acmeAllowedHosts = new[] { acmeHost, "disabled.example.test" };
var acmeProfile = new IngressAcmeProfile(acmeDirectory, "ops@example.test", acmeAllowedHosts, "/var/lib/wafish-acme", "/etc/wafish/ca.pem");
acmeAllowedHosts[0] = "unexpected.example.test";
var acmeConfig = config with { Routes = [route with { Host = acmeHost }] };
var acmeCaddy = new CaddyIngressCompiler(acmeProfile: acmeProfile);
var acmeTraefik = new TraefikIngressCompiler(acmeProfile: acmeProfile);
var caddyAcmeConfig = acmeCaddy.Compile(acmeConfig);
var caddyAcmeIssuer = caddyAcmeConfig["apps"]!["tls"]!["automation"]!["policies"]![0]!["issuers"]![0]!;
Require(caddyAcmeIssuer["ca"]!.GetValue<string>() == acmeDirectory.AbsoluteUri &&
    caddyAcmeIssuer["test_ca"]!.GetValue<string>() == acmeDirectory.AbsoluteUri &&
    caddyAcmeIssuer["challenges"]!["http"]!["disabled"]!.GetValue<bool>() &&
    caddyAcmeIssuer["trusted_roots_pem_files"]![0]!.GetValue<string>() == "/etc/wafish/ca.pem" &&
    caddyAcmeConfig["storage"]!["root"]!.GetValue<string>() == "/var/lib/wafish-acme",
    "Caddy: explicit ACME endpoint, persistent storage, TLS-ALPN and no fallback CA");
Require(caddyAcmeConfig["apps"]!["tls"]!["automation"]!["policies"]![0]!["subjects"]!.AsArray().Count == 1 &&
    !caddyAcmeConfig.ToJsonString().Contains("disabled.example.test", StringComparison.Ordinal), "Caddy: active names only");
var acmeStartup = acmeTraefik.CompileAcmeStartupConfiguration();
var resolverName = acmeStartup["certificatesResolvers"]!.AsObject().Single().Key;
var traefikAcmeResolver = acmeStartup["certificatesResolvers"]![resolverName]!["acme"]!;
Require(acmeStartup["entryPoints"]!["websecure"]!["address"]!.GetValue<string>() == ":443" &&
    traefikAcmeResolver["caServer"]!.GetValue<string>() == acmeDirectory.AbsoluteUri &&
    traefikAcmeResolver["storage"]!.GetValue<string>() == "/var/lib/wafish-acme/acme.json" &&
    traefikAcmeResolver["tlsChallenge"] is JsonObject && traefikAcmeResolver["httpChallenge"] is null &&
    traefikAcmeResolver["caCertificates"]![0]!.GetValue<string>() == "/etc/wafish/ca.pem" &&
    !traefikAcmeResolver["caSystemCertPool"]!.GetValue<bool>(),
    "Traefik: startup resolver, persistent storage, TLS-ALPN and private CA trust");
Require(acmeTraefik.Compile(acmeConfig)["http"]!["routers"]!["wafish-website"]!["tls"]!["certResolver"]!.GetValue<string>() == resolverName && resolverName.StartsWith("wafish-acme-", StringComparison.Ordinal),
    "Traefik: dynamic routes reference only the host-owned resolver");
var changedAcme = new TraefikIngressCompiler(acmeProfile: new IngressAcmeProfile(
    new Uri("https://different-ca.example.test/dir"), "ops@example.test", [acmeHost], "/var/lib/wafish-acme"));
Require(changedAcme.CompileAcmeStartupConfiguration()["certificatesResolvers"]!.AsObject().Single().Key != resolverName,
    "Traefik: a changed startup profile uses a new resolver identity");
Reject(() => new IngressAcmeProfile(new Uri("http://ca.example.test/dir"), "ops@example.test", [acmeHost], "/state"));
Reject(() => new IngressAcmeProfile(acmeDirectory, "Operator <ops@example.test>", [acmeHost], "/state"));
Reject(() => new IngressAcmeProfile(acmeDirectory, "ops@example.test", [], "/state"));
Reject(() => new IngressAcmeProfile(acmeDirectory, "ops@example.test", ["*.example.test"], "/state"));
Reject(() => new IngressAcmeProfile(acmeDirectory, "ops@example.test", [acmeHost, acmeHost.ToUpperInvariant()], "/state"));
Reject(() => new IngressAcmeProfile(acmeDirectory, "ops@example.test", [acmeHost], "/state/../other"));
Reject(() => new IngressAcmeProfile(acmeDirectory, "ops@example.test", [acmeHost], "/state", "ca.pem"));
Reject(() => new CaddyIngressCompiler(internalTls: true, acmeProfile: acmeProfile).Compile(acmeConfig));
Reject(() => new CaddyIngressCompiler(httpsPort: 8443, acmeProfile: acmeProfile).Compile(acmeConfig));
Reject(() => new TraefikIngressCompiler(certificateResolver: "another", acmeProfile: acmeProfile).CompileAcmeStartupConfiguration());
foreach (IIngressCompiler compiler in new IIngressCompiler[] { acmeCaddy, acmeTraefik })
{
    Reject(() => compiler.Compile(acmeConfig with { Routes = [route with { Host = "unexpected.example.test" }] }));
    Reject(() => compiler.Compile(acmeConfig with { FileCertificates = [certificate with { Host = acmeHost }] }));
    Require(!compiler.Compile(acmeConfig with { Routes = [] }).ToJsonString().Contains(acmeHost, StringComparison.Ordinal), "ACME: empty deployment requests no new names");
}
var directory = Directory.CreateTempSubdirectory();
try
{
    var writer = new TraefikConfigurationWriter(directory.FullName);
    await writer.WriteAsync(traefikConfig);
    await writer.WriteAsync(traefik.Compile(config with { Routes = [] }));
    var actual = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(directory.FullName, "wafish-managed.yaml")))!;
    Require(actual["http"]!["routers"]!.AsObject().Count == 0, "Traefik: remove routes");
    Require(directory.GetFiles().Length == 1, "Traefik: temporary files cleaned up");
}
finally
{
    directory.Delete(recursive: true);
}
var snapshot = GatewaySnapshot.Empty with
{
    Version = 12,
    Routes =
    [
        new RouteConfig { RouteId = "one", ClusterId = "backend", Match = new RouteMatch { Hosts = ["site.dev.localhost"], Path = "/one/{**rest}" } },
        new RouteConfig { RouteId = "two", ClusterId = "backend", Match = new RouteMatch { Hosts = ["site.dev.localhost"], Path = "/two/{**rest}" }, AuthorizationPolicy = "protected" },
        new RouteConfig { RouteId = "unapproved", ClusterId = "backend", Match = new RouteMatch { Hosts = ["private.dev.localhost"] } },
        new RouteConfig { RouteId = "wildcard", ClusterId = "backend", Match = new RouteMatch { Hosts = ["*.dev.localhost"] } }
    ],
    Clusters = [new ClusterConfig { ClusterId = "backend", Destinations = new Dictionary<string, DestinationConfig> { ["private"] = new() { Address = "http://private-backend:5000" } } }]
};
var origin = new Uri("http://wafish-proxy:8080");
var projected = GatewayIngressPreview.Project(snapshot, ["SITE.dev.localhost", "unknown.dev.localhost"], origin);
Require(projected.Revision == 12 && projected.Routes.Count == 1, "Projection: active explicitly approved exact hosts only");
Require(projected.Routes[0].Destinations.Single() == origin, "Projection: must route through Wafish, never directly to cluster");
foreach (IIngressCompiler compiler in new IIngressCompiler[] { caddy, traefik })
{
    var native = compiler.Compile(projected).ToJsonString();
    Require(native.Contains("wafish-proxy") && !native.Contains("private-backend"), "Projection: protected route cannot bypass Wafish");
}
Require(GatewayIngressPreview.Project(snapshot with { Routes = [] }, ["site.dev.localhost"], origin).Routes.Count == 0, "Projection: deleted host omitted");
Reject(() => GatewayIngressPreview.Project(snapshot, ["*.dev.localhost"], origin));
Reject(() => GatewayIngressPreview.Project(snapshot, [], new Uri("https://wafish-proxy")));
var direct = new IngressRoute("direct", "direct.dev.localhost", [new Uri("http://public-one:8080"), new Uri("http://public-two:8080")]);
var ownership = new NativeIngressOwnership([direct]);
var exactSnapshot = snapshot with { Routes = snapshot.Routes.Where(route => route.RouteId != "wildcard").ToImmutableArray() };
var hybrid = ownership.Project(exactSnapshot, ["site.dev.localhost"], origin);
Require(hybrid.Routes.Count == 2, "Ownership: hybrid routes");
Require(hybrid.Routes.Single(route => route.Host == direct.Host).ExecutionMode == IngressExecutionMode.NativeDirect,
    "Ownership: separately declared native app");
Require(hybrid.Routes.Single(route => route.Host == "site.dev.localhost").ExecutionMode == IngressExecutionMode.WafishInline,
    "Ownership: protected route remains inline");
foreach (IIngressCompiler compiler in new IIngressCompiler[] { caddy, traefik })
{
    var generated = compiler.Compile(hybrid).ToJsonString();
    Require(generated.Contains("public-one") && generated.Contains("public-two") && generated.Contains("wafish-proxy") &&
        !generated.Contains("private-backend"), "Ownership: native destinations only from independent application declaration");
}
Reject(() => ownership.Project(snapshot, ["site.dev.localhost"], origin));
Reject(() => ownership.Project(exactSnapshot, ["DIRECT.dev.localhost"], origin));
Reject(() => ownership.ValidateGatewayRoutes([new RouteConfig { RouteId = "conflict", Match = new RouteMatch { Hosts = ["DIRECT.dev.localhost"] }, AuthorizationPolicy = "protected" }]));
Reject(() => ownership.ValidateGatewayRoutes([new RouteConfig { RouteId = "catch-all", Match = new RouteMatch { Path = "/{**rest}" } }]));
Reject(() => ownership.ValidateGatewayRoutes([new RouteConfig { RouteId = "port", Match = new RouteMatch { Hosts = ["direct.dev.localhost:443"] } }]));
var guardedPublisher = new NativeIngressOwnershipPublisher(ownership);
guardedPublisher.Publish(exactSnapshot);
Reject(() => guardedPublisher.Publish(snapshot with { Version = 13 }));
Require(guardedPublisher.Current.Version == exactSnapshot.Version, "Ownership: conflicting publication leaves active snapshot intact");
var managedDirectory = Directory.CreateTempSubdirectory();
try
{
    var selectionPath = Path.Combine(managedDirectory.FullName, "applications.json");
    var selection = new NativeApplicationSelection(selectionPath, "catalog", ownership);
    var managedPublisher = new FixtureSnapshotPublisher { Current = exactSnapshot };
    var managedTarget = new FixtureDeploymentTarget("Caddy");
    var managed = new GatewayIngressSynchronizer(managedPublisher,
        new IngressDeploymentCoordinator(caddy, managedTarget), ["site.dev.localhost"], origin, ownership, selection);
    Require(managed.Preview().Routes.Count == 1 && managed.GetApplications().Revision == 0, "Catalog: disabled until explicitly selected");
    Reject(() => ownership.ValidateGatewayRoutes([new RouteConfig { RouteId = "reserved", Match = new RouteMatch { Hosts = ["direct.dev.localhost"] } }]));
    var saved = await managed.SaveApplicationsAsync(0, ["direct"]);
    Require(saved.Revision == 1 && managedTarget.Deliveries == 0 && managed.Preview().Routes.Count == 2, "Catalog: staged selection, no provider write");
    try
    {
        await managed.SynchronizeAsync(exactSnapshot.Version, 0);
        throw new Exception("Stale selection accepted.");
    }
    catch (NativeApplicationSelectionConflictException)
    {
        Require(managedTarget.Deliveries == 0, "Catalog: stale selection does not deploy");
    }
    await managed.SynchronizeAsync(exactSnapshot.Version, 1);
    Require(managedTarget.Deliveries == 1, "Catalog: reviewed selection deployed");
    Require((await managed.ReconcileAsync()).Outcome == IngressReconciliationOutcome.ManualSynchronizationRequired,
        "Catalog: no automatic staged selection deployment");
    var restored = new NativeApplicationSelection(selectionPath, "catalog", ownership);
    Require(restored.Current.Revision == 1 && restored.Current.EnabledIds.SequenceEqual(["direct"]), "Catalog: persisted selection restored");
    await managed.SaveApplicationsAsync(1, []);
    Require(managed.Preview().Routes.Count == 1 && managedTarget.Deliveries == 1, "Catalog: disabling staged, not deployed");
    Reject(() => ownership.ValidateGatewayRoutes([new RouteConfig { RouteId = "reserved", Match = new RouteMatch { Hosts = ["direct.dev.localhost"] } }]));
}
finally
{
    managedDirectory.Delete(recursive: true);
}
var hybridPublisher = new FixtureSnapshotPublisher { Current = exactSnapshot };
var hybridTarget = new FixtureDeploymentTarget("Caddy");
var hybridSynchronizer = new GatewayIngressSynchronizer(hybridPublisher,
    new IngressDeploymentCoordinator(caddy, hybridTarget), ["site.dev.localhost"], origin, ownership);
Require(hybridSynchronizer.Preview().Routes.Count == 2, "Ownership: synchronizer uses hybrid projection");
await hybridSynchronizer.SynchronizeAsync(exactSnapshot.Version);
Require(hybridTarget.Deliveries == 1, "Ownership: explicitly composed hybrid config delivered");
hybridPublisher.Current = snapshot with { Version = 13 };
try
{
    await hybridSynchronizer.SynchronizeAsync(13);
    throw new Exception("Ambiguous ownership accepted.");
}
catch (ArgumentException)
{
    Require(hybridTarget.Deliveries == 1, "Ownership: conflict rejected before delivery");
}

var raw = new JsonObject
{
    ["routers"] = new JsonObject { ["wafish-website@file"] = traefikConfig["http"]!["routers"]!["wafish-website"]!.DeepClone() },
    ["services"] = new JsonObject { ["wafish-website@file"] = traefikConfig["http"]!["services"]!["wafish-website"]!.DeepClone() }
};
raw["routers"]!["wafish-website@file"]!["status"] = "enabled";
raw["services"]!["wafish-website@file"]!["status"] = "enabled";
Require(TraefikDeploymentTarget.Matches(traefikConfig, raw), "Traefik: observed matching router and service");
raw["routers"]!["wafish-website@file"]!["status"] = "disabled";
Require(!TraefikDeploymentTarget.Matches(traefikConfig, raw), "Traefik: disabled router not verified");
raw["routers"]!["wafish-website@file"]!["status"] = "enabled";
Require(!TraefikDeploymentTarget.Matches(traefik.Compile(config with { Routes = [] }), raw), "Traefik: stale route not verified");

var target = new FixtureDeploymentTarget("Caddy");
var coordinator = new IngressDeploymentCoordinator(caddy, target, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(5));
var firstStatus = await coordinator.DeployAsync(config);
Require(firstStatus.Phase == IngressDeploymentPhase.Observed && firstStatus.LastObservedRevision == 1, "Coordinator: observed revision");
target.Observe = false;
var secondStatus = await coordinator.DeployAsync(config with { Revision = 2 });
Require(secondStatus.Phase == IngressDeploymentPhase.Unverified && secondStatus.DesiredRevision == 2 &&
    secondStatus.LastObservedRevision == 1, "Coordinator: delivery alone does not advance observation");
try
{
    await coordinator.DeployAsync(config);
    throw new Exception("Stale revision accepted.");
}
catch (InvalidOperationException)
{
    Require(target.Deliveries == 2, "Coordinator: stale revision not delivered");
}
target.Observe = true;
var retry = await coordinator.DeployAsync(config with { Revision = 2 });
Require(retry.Phase == IngressDeploymentPhase.Observed && retry.LastObservedRevision == 2, "Coordinator: retry same revision");
target.FailDelivery = true;
try
{
    await coordinator.DeployAsync(config with { Revision = 3 });
    throw new Exception("Delivery failure not propagated.");
}
catch (IOException)
{
    Require(coordinator.Status.Phase == IngressDeploymentPhase.Unverified && coordinator.Status.LastObservedRevision == 2,
        "Coordinator: failed write does not assert rollback or advance observation");
}
var publisher = new FixtureSnapshotPublisher { Current = snapshot };
var bridgeTarget = new FixtureDeploymentTarget("Caddy");
var bridgeCoordinator = new IngressDeploymentCoordinator(caddy, bridgeTarget);
var synchronizer = new GatewayIngressSynchronizer(publisher, bridgeCoordinator, ["site.dev.localhost"], origin);
Require(synchronizer.Preview().Revision == 12 && bridgeTarget.Deliveries == 0, "Synchronizer: preview does not deploy");
try
{
    await synchronizer.SynchronizeAsync(11);
    throw new Exception("Stale snapshot accepted.");
}
catch (IngressSnapshotConflictException)
{
    Require(bridgeTarget.Deliveries == 0, "Synchronizer: stale snapshot not delivered");
}
Require((await synchronizer.SynchronizeAsync(12)).LastObservedRevision == 1, "Synchronizer: active snapshot deployed");
publisher.Current = snapshot with { Version = 13, Routes = [] };
Require(synchronizer.Preview().Routes.Count == 0, "Synchronizer: deleted hosts removed");
Require((await synchronizer.SynchronizeAsync(13)).LastObservedRevision == 2, "Synchronizer: deletion deployed");

var deployment = new DeploymentOptions
{
    Mode = DeploymentMode.Split,
    ResolvedEndpoints =
    [
        new EndpointRoleMap { Port = 8080, IpAddress = "127.0.0.1", Role = "Proxy" },
        new EndpointRoleMap { Port = 8081, IpAddress = "127.0.0.1", Role = "Dashboard" }
    ]
};
var loopback = new Uri("http://127.0.0.1:8080");
Require(IngressAdministrationEndpoints.HasDedicatedLoopbackProxy(deployment, loopback, 8081), "Administration: split listener allowed");
Require(!IngressAdministrationEndpoints.HasDedicatedLoopbackProxy(deployment, loopback, 8080), "Administration: shared listener denied");
Require(!IngressAdministrationEndpoints.HasDedicatedLoopbackProxy(deployment, origin, 8081), "Administration: arbitrary origin denied");
deployment.Mode = DeploymentMode.AllInOne;
Require(!IngressAdministrationEndpoints.HasDedicatedLoopbackProxy(deployment, loopback, 8081), "Administration: all-in-one denied");
var stateDirectory = Directory.CreateTempSubdirectory();
try
{
    var journal = new FileIngressDeploymentJournal(Path.Combine(stateDirectory.FullName, "state.json"));
    var journalTarget = new FixtureDeploymentTarget("Caddy");
    var durable = new IngressDeploymentCoordinator(caddy, journalTarget, journal: journal, journalScope: "fixture");
    Require((await durable.DeployAsync(config)).Phase == IngressDeploymentPhase.Observed, "Journal: observed deployment");
    Require(journal.Load()?.Status.LastObservedRevision == 1, "Journal: revision persisted");

    var restarted = new IngressDeploymentCoordinator(caddy, journalTarget, journal: journal, journalScope: "fixture");
    Require(restarted.Status.Phase == IngressDeploymentPhase.Unverified && restarted.Status.LastObservedRevision == 1,
        "Journal: historical observation is not current after restart");
    Require((await restarted.RecheckAsync(config)).Phase == IngressDeploymentPhase.Observed && journalTarget.Deliveries == 1,
        "Journal: recheck does not redeploy");
    journalTarget.Observe = false;
    Require((await restarted.RecheckAsync(config)).Phase == IngressDeploymentPhase.Unverified,
        "Journal: drift makes observation unverified");
    Require(journalTarget.Deliveries == 1, "Journal: drift check does not overwrite provider");
    try
    {
        await restarted.DeployAsync(config with { Revision = 0 });
        throw new Exception("Stale durable revision accepted.");
    }
    catch (InvalidOperationException)
    {
        Require(journalTarget.Deliveries == 1, "Journal: stale revision not delivered after restart");
    }
    try
    {
        _ = new IngressDeploymentCoordinator(caddy, journalTarget, journal: journal, journalScope: "other");
        throw new Exception("Wrong journal scope accepted.");
    }
    catch (InvalidDataException)
    {
    }

    var sequenceJournal = new FileIngressDeploymentJournal(Path.Combine(stateDirectory.FullName, "sequence.json"));
    var sequenceTarget = new FixtureDeploymentTarget("Caddy");
    var sequencePublisher = new FixtureSnapshotPublisher { Current = snapshot };
    var sequence = new GatewayIngressSynchronizer(sequencePublisher,
        new IngressDeploymentCoordinator(caddy, sequenceTarget, journal: sequenceJournal, journalScope: "sequence"),
        ["site.dev.localhost"], origin);
    Require((await sequence.SynchronizeAsync(12)).LastObservedRevision == 1, "Sequence: first deployment");
    sequencePublisher.Current = snapshot with { Version = 1 };
    var afterRestart = new GatewayIngressSynchronizer(sequencePublisher,
        new IngressDeploymentCoordinator(caddy, sequenceTarget, journal: sequenceJournal, journalScope: "sequence"),
        ["site.dev.localhost"], origin);
    Require((await afterRestart.SynchronizeAsync(1)).LastObservedRevision == 1 && sequenceTarget.Deliveries == 1,
        "Sequence: reset snapshot version and identical content do not trigger reload");
    sequencePublisher.Current = snapshot with { Version = 2, Routes = [] };
    Require((await afterRestart.SynchronizeAsync(2)).LastObservedRevision == 2 && sequenceTarget.Deliveries == 2,
        "Sequence: changed content allocates next native deployment revision");

    var failingJournal = new FixtureFailingJournal();
    var blockedTarget = new FixtureDeploymentTarget("Caddy");
    var blocked = new IngressDeploymentCoordinator(caddy, blockedTarget, journal: failingJournal, journalScope: "blocked");
    try
    {
        await blocked.DeployAsync(config);
        throw new Exception("Journal failure ignored.");
    }
    catch (IOException)
    {
        Require(blockedTarget.Deliveries == 0, "Journal: failed intent persistence prevents deployment");
    }
}
finally
{
    stateDirectory.Delete(recursive: true);
}
foreach (IIngressCompiler compiler in new IIngressCompiler[] { caddy, traefik })
{
    var automaticTarget = new FixtureDeploymentTarget(compiler.Name);
    var automatic = new IngressDeploymentCoordinator(compiler, automaticTarget);
    var next = config with { Revision = 2, Routes = [] };
    Require((await automatic.ReconcileDesiredAsync(config)).Outcome == IngressReconciliationOutcome.ManualSynchronizationRequired &&
        automaticTarget.Deliveries == 0, "Automatic: never bootstrap");
    await automatic.SynchronizeDesiredAsync(config);
    Require((await automatic.ReconcileDesiredAsync(config)).Outcome == IngressReconciliationOutcome.Observed &&
        automaticTarget.Deliveries == 1, "Automatic: unchanged configuration not rewritten");
    automaticTarget.Observe = false;
    Require((await automatic.ReconcileDesiredAsync(next)).Outcome == IngressReconciliationOutcome.DriftDetected &&
        automaticTarget.Deliveries == 1, "Automatic: changed intent cannot overwrite drift");
    Require((await automatic.ReconcileDesiredAsync(config)).Outcome == IngressReconciliationOutcome.DriftDetected &&
        automaticTarget.Deliveries == 1, "Automatic: unchanged intent cannot repair drift");
    automaticTarget.Observe = true;
    Require((await automatic.ReconcileDesiredAsync(next)).Outcome == IngressReconciliationOutcome.Applied &&
        automaticTarget.Deliveries == 2, "Automatic: verified baseline permits changed intent");
}
var automaticDirectory = Directory.CreateTempSubdirectory();
try
{
    var automaticJournal = new FileIngressDeploymentJournal(Path.Combine(automaticDirectory.FullName, "state.json"));
    var automaticTarget = new FixtureDeploymentTarget("Caddy");
    var firstProcess = new IngressDeploymentCoordinator(caddy, automaticTarget, journal: automaticJournal, journalScope: "automatic");
    await firstProcess.SynchronizeDesiredAsync(config);
    var newProcess = new IngressDeploymentCoordinator(caddy, automaticTarget, journal: automaticJournal, journalScope: "automatic");
    var next = config with { Routes = [] };
    Require((await newProcess.ReconcileDesiredAsync(next)).Outcome == IngressReconciliationOutcome.ManualSynchronizationRequired &&
        automaticTarget.Deliveries == 1, "Automatic: changed intent after restart requires manual approval without baseline");
    Require((await newProcess.ReconcileDesiredAsync(config)).Outcome == IngressReconciliationOutcome.Observed,
        "Automatic: matching persisted fingerprint restores baseline by observation");
    Require((await newProcess.ReconcileDesiredAsync(next)).Outcome == IngressReconciliationOutcome.Applied &&
        automaticTarget.Deliveries == 2, "Automatic: verified restored baseline allows next change");
}
finally
{
    automaticDirectory.Delete(recursive: true);
}
Console.WriteLine("Ingress compiler and deployment regression checks passed.");

static void Require(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static void Reject(Action action)
{
    try
    {
        action();
    }
    catch (ArgumentException)
    {
        return;
    }
    throw new InvalidOperationException("Invalid configuration was accepted.");
}

sealed class FixtureDeploymentTarget(string name) : IIngressDeploymentTarget
{
    public string Name => name;
    public bool Observe { get; set; } = true;
    public bool FailDelivery { get; set; }
    public int Deliveries { get; private set; }

    public Task DeliverAsync(JsonObject configuration, CancellationToken cancellationToken)
    {
        Deliveries++;
        if (FailDelivery)
        {
            throw new IOException("Fixture write failure");
        }
        return Task.CompletedTask;
    }

    public Task<bool> IsObservedAsync(JsonObject configuration, CancellationToken cancellationToken) =>
        Task.FromResult(Observe);
}

sealed class FixtureSnapshotPublisher : IGatewaySnapshotPublisher
{
    public GatewaySnapshot Current { get; set; } = GatewaySnapshot.Empty;

    public GatewaySnapshot Publish(GatewaySnapshot snapshot)
    {
        Current = snapshot;
        return snapshot;
    }
}

sealed class FixtureFailingJournal : IIngressDeploymentJournal
{
    public IngressDeploymentRecord? Load() => null;
    public void Save(IngressDeploymentRecord record) => throw new IOException("Fixture journal write failure.");
}
