# Running StreamVault on an Apple Silicon Mac

Written for an M4 with 16 GB of memory and a 256 GB disk. Every image in the Compose files has a `linux/arm64` build, and the services are compiled for the machine that builds them, so nothing needs Rosetta.

> These steps were followed on an M4 on 30 December 2026 with Docker Desktop 4.43.1. If a step does not match what you see, correct it here.

## 1. Docker Desktop

- Use version 4.39 or newer. Older versions crash every Java program on an M4, and Elasticsearch is one.
- **Settings → Resources**: keep the memory limit at the default 8 GB (half of the machine). Set the disk usage limit to about 64 GB before the first build: lowering it later deletes every image and volume.

`git`, `curl` and `jq` are needed on the Mac itself. Install `jq` with `brew install jq` if `jq --version` fails.

## 2. Get the code

Clone the repository. Do not copy the folder from Windows: its scripts have Windows line endings and do not start on macOS, and it holds Windows builds.

```bash
git clone https://github.com/muharremtekin/stream-vault.git
cd stream-vault
```

## 3. Create `.env`

This fills every required secret with a random value. Run it once: the databases keep the passwords of their first start.

```bash
cp .env.example .env
for name in POSTGRES_PASSWORD JWT_SECRET RABBITMQ_PASS MINIO_ACCESS_KEY MINIO_SECRET_KEY GRAFANA_ADMIN_PASSWORD SEED_DEMO_PASSWORD; do
  sed -i.bak "s/^$name=\$/$name=Aa1$(openssl rand -hex 16)/" .env
done
rm .env.bak
docker compose config --quiet && echo "configuration is complete"
```

`SEED_DEMO_PASSWORD` is the password of the demo accounts listed in the [README](../README.md#seed-accounts).

## 4. Build and start

Build the Rust service on its own first. It is the heaviest build, and the others would compete with it for memory.

```bash
docker compose build encoding-service
docker compose up --build -d
docker compose ps
```

Continue when every service is `healthy`.

## 5. Fill search and recommendations

The 30 sample titles are written without events, so load them once:

```bash
./scripts/seed-search-index.sh
./scripts/republish-catalog.sh
```

## 6. Check

```bash
curl -s http://localhost:8081/health
curl -s "http://localhost:5005/api/search?q=Interstellar"
```

The second command asks the search service directly, because the gateway accepts a search only from a signed-in user.

Then open http://localhost:3001 and sign in as `premium@streamvault.com`. `./scripts/test-e2e.sh` tests the whole flow, but it leaves a test user and test content behind.

## If something goes wrong

| What you see | What to do |
|--------------|------------|
| `docker` commands hang and never answer | Quit Docker Desktop and open it again. If it does not quit, end `com.docker.backend` in Activity Monitor |
| `elasticsearch` exits with code 134, `SIGILL` in its log | Update Docker Desktop |
| A build stops with `Killed` or exit code 137 | Stop the stack and build the services one at a time: `docker compose build <service>` |
| Containers restart with exit code 137 while a video is encoded | Set `ENCODING_MAX_CONCURRENT_JOBS=1` in `.env`, then `docker compose up -d` |
| The machine is slow | Leave `observability` out of `COMPOSE_PROFILES`. With it the container limits add up to about 10 GB |
| The disk fills up | `docker image prune` and `docker builder prune`. The next build is slower |

## Running a service without Docker

See [Running a Service on the Host](../README.md#running-a-service-on-the-host). Two Homebrew packages need care: the current .NET SDK does not run these .NET 10 projects, so install `dotnet@10`, and it is not on `PATH` until you add it. `scripts/generate-proto.sh` is not a setup step: run it only after changing a `.proto` file.
