# Fleet qualification host

This host runs only through [the fleet qualification script](../../scripts/test-console-fleet.py). It starts a controller, managed gateway, or standalone gateway on an isolated test network. The script supplies separate credentials, temporary certificates, and private storage for each process. Only the east gateway registers the fixture authorization policy. This difference produces a real partial activation during the rollout test.
