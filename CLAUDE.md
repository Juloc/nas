# NAS: start here

NAS lets the owner's network storage sleep until someone needs it and wakes it on request: awake hours, an ask before another app wakes it, a look at state, space and disks.

Built on the shared framework.

`base/` is a copy and is never edited here; a fault or a missing part is mended in the base repository. How an app is built: [base/START.md](base/START.md). What runs and what is open: [docs/STATE.md](docs/STATE.md).

## Special here

- When in doubt the NAS stays awake: a mistake must cost power, never data.
- Other apps wake it only after a person's click; only the AI may wake without one, at most once an hour.
- The DSM account is an administrator account: the password is sealed (`SecretBox`), shown on no page, logged nowhere.
- While "Automatik" is off the app never contacts the NAS.
- The door `/api/nas/v1` (scopes `nas.status`, `nas.wake`) is what other apps rely on: change it only together with them.
- SSH.NET is the one package beyond the base, by the owner's yes.
- Tested against fakes only (NAS, hub, host agent); the target is a DS412+ on DSM 6.2.

## Where things are

| Path | What |
|---|---|
| `src/Nas/Logic` | windows, leases, rates, wake and sleep rules |
| `src/Nas/Service` | one class per operation, also the AI tools |
| `src/Nas/Integrations` | DSM adapter and the waker through the hub's host agent |
| `src/Nas/Workers` | the loop that looks, wakes and shuts down |
| `src/Nas/Migrations` | numbered SQL, only added |
| `flows` | UI flows walked by the checks |
| `store/install.json` | the store entry |

## Look up when needed

- [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md): build and test; the section "For other apps"
- [docs/DECISIONS.md](docs/DECISIONS.md): why things are as they are
- [docs/PLAN.md](docs/PLAN.md): the plan; the server side (M5) is not built

## Run and check

- Run: `docker compose up -d --build`; without Docker see [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).
- Test what you changed: `devq nice -n 10 dotnet test --project tests/Nas.Tests/Nas.Tests.csproj -- --filter-class "*<Name>*"` with `BASE_TEST_DB` set. All checks run on GitHub on every push to `dev`.
- Quick to the dev server, tests run beside it on GitHub; only what touches data, database, sign-in or rights, and a release, waits for green.
