# Redis for .NET Developers
## 2027 Edition — C# and .NET 11

> A free ebook and sample repo for .NET developers who want to use Redis properly: caching, counters, leaderboards, messaging, streams, and vector search for AI features. Every chapter has runnable C# code and tests that run against Redis, Valkey and Garnet.

[![Build](https://github.com/taswar/RedisForNetDevelopers/actions/workflows/dotnet.yml/badge.svg)](https://github.com/taswar/RedisForNetDevelopers/actions/workflows/dotnet.yml)
![.NET 11](https://img.shields.io/badge/.NET-11.0-512BD4?logo=dotnet&logoColor=white)
![Redis 8](https://img.shields.io/badge/Redis-8-DC382D?logo=redis&logoColor=white)
[![Code: MIT](https://img.shields.io/badge/Code-MIT-yellow.svg)](LICENSE)
[![Book: CC BY-NC 4.0](https://img.shields.io/badge/Book-CC%20BY--NC%204.0-lightgrey.svg)](LICENSE-BOOK)
[![PRs Welcome](https://img.shields.io/badge/PRs-welcome-brightgreen.svg)](CONTRIBUTING.md)

<p align="center">
  <img src="./cover/RedisForDotNetDevelopers-Cover.png" alt="Redis for .NET Developers, 2027 edition ebook cover" width="320"/>
</p>

The ebook is being written in the open, one part at a time, and will be free on Leanpub.

- 📖 **Blog series:** [Redis for .NET Developers](https://taswar.zeytinsoft.com/category/redis/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=walkthrough)
- ⭐ **Found it useful?** Star the repo so other .NET developers can find it.
- 🤖 **More C# samples:** [AI models for C# developers](https://taswar.zeytinsoft.com/foundry-ai-models-csharp/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=ai-models-hub)
- 📘 **Another free ebook:** [Prompt Engineering for .NET Developers](https://github.com/taswar/PromptEngineeringForDotNetDevelopers)

---

## 🚀 Start in 5 Minutes

```bash
git clone https://github.com/taswar/RedisForNetDevelopers.git
cd RedisForNetDevelopers
docker compose up -d
cd chapter-01/src/ConnectingToRedis
dotnet run
```

## Prerequisites

- .NET 11 SDK
- Docker, for the Redis server and the tests
- An IDE: Visual Studio 2026, VS Code with C# Dev Kit, or Rider

## How to Use This Book

Each chapter folder has:

- `chapter-NN-<topic>.md`: the chapter text
- `src/`: a runnable .NET 11 project
- `tests/`: tests that run the chapter's code against Redis 8, Valkey 9 and Garnet in containers

Run every test from the repo root with Docker running:

```bash
dotnet test
```

To run only the tests that don't need Docker:

```bash
dotnet test --filter-not-trait "Category=Integration"
```

## Chapters

| # | Chapter | Status |
|---|---------|--------|
| | **Part 1 — Foundations** | |
| 1 | [Connecting to Redis from .NET 11](chapter-01/chapter-01-connecting-to-redis.md) | ✅ Draft |
| 2 | [Strings and counters](chapter-02/chapter-02-strings-and-counters.md) | ✅ Draft |
| 3 | [Hashes, with per-field expiration](chapter-03/chapter-03-hashes.md) | ✅ Draft |
| 4 | [Lists](chapter-04/chapter-04-lists.md) | ✅ Draft |
| 5 | [Sets](chapter-05/chapter-05-sets.md) | ✅ Draft |
| 6 | [Sorted sets and leaderboards](chapter-06/chapter-06-sorted-sets.md) | ✅ Draft |
| 7 | [HyperLogLog and bitmaps](chapter-07/chapter-07-hyperloglog-and-bitmaps.md) | ✅ Draft |
| 8 | [Geospatial queries](chapter-08/chapter-08-geospatial.md) | ✅ Draft |
| | **Part 2 — Messaging and coordination** | |
| 9 | Pub/Sub | Planned |
| 10 | Streams and consumer groups | Planned |
| 11 | Pipelining and batching | Planned |
| 12 | Transactions and optimistic locking | Planned |
| 13 | Lua scripts and Redis Functions | Planned |
| | **Part 3 — Redis in .NET apps** | |
| 14 | `IDistributedCache` and HybridCache | Planned |
| 15 | ASP.NET Core: output caching, session and rate limiting | Planned |
| 16 | Redis with Aspire | Planned |
| | **Part 4 — Redis and AI** | |
| 17 | JSON documents | Planned |
| 18 | Search with the Query Engine | Planned |
| 19 | Vector search and semantic caching | Planned |
| | **Part 5 — Running Redis** | |
| 20 | Redis, Valkey or Garnet: compatibility and benchmarks | Planned |
| 21 | Redis in the cloud: Azure Managed Redis, AWS ElastiCache and MemoryDB, Google Memorystore | Planned |

## Classic Edition (2015–2017)

The original samples target .NET Framework 4.5–4.6 and .NET Core 2.2. They're kept as they were in the [`classic`](classic) folder and under the [`v1.0.0`](https://github.com/taswar/RedisForNetDevelopers/tree/v1.0.0) tag.

| # | Topic | Project | Blog post |
|---|-------|---------|-----------|
| 1 | Connecting to Redis | [1.RedisConnection](classic/1.RedisConnection) | [Connecting with C#](https://taswar.zeytinsoft.com/redis-for-net-developer-connecting-with-c/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-for-net-developer-connecting-with-c) |
| 2 | String data type | [2.RedisString](classic/2.RedisString) | [String data type](https://taswar.zeytinsoft.com/redis-for-net-developer-string-datatype/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-for-net-developer-string-datatype) |
| 3 | Strings as integers | [3.RedisStringsAsInt](classic/3.RedisStringsAsInt) | [String data type, part 2](https://taswar.zeytinsoft.com/redis-net-developer-redis-string-datatype-part-2/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-net-developer-redis-string-datatype-part-2) |
| 4 | Hash data type | [4.RedisHashes](classic/4.RedisHashes) | [Hash data type](https://taswar.zeytinsoft.com/redis-hash-datatype/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-hash-datatype) |
| 5 | List data type | [5.RedisList](classic/5.RedisList) | [List data type](https://taswar.zeytinsoft.com/redis-list/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-list) |
| 6 | Set data type | [6.RedisSet](classic/6.RedisSet) | [Set data type](https://taswar.zeytinsoft.com/redis-sets-datatype/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-sets-datatype) |
| 7 | Sorted set data type | [7.RedisSortedSets](classic/7.RedisSortedSets) | [Sorted set data type](https://taswar.zeytinsoft.com/redis-sorted-sets-datatype/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-sorted-sets-datatype) |
| 8 | HyperLogLog | [8.RedisHyperLogLog](classic/8.RedisHyperLogLog) | [HyperLogLog](https://taswar.zeytinsoft.com/redis-hyperloglog/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-hyperloglog) |
| 9 | Pub/Sub | [9.RedisPubSub](classic/9.RedisPubSub) | [Pub/Sub](https://taswar.zeytinsoft.com/redis-pub-sub/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-pub-sub) |
| 10 | Pipelining and batching | [10.RedisPipeline](classic/10.RedisPipeline) | [Pipeline and batching](https://taswar.zeytinsoft.com/redis-pipeline-batching/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-pipeline-batching) |
| 11 | Transactions | [11.RedisTransaction](classic/11.RedisTransaction) | [Transactions](https://taswar.zeytinsoft.com/redis-transactions/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-transactions) |
| 12 | Lua scripting | [12.RedisLua](classic/12.RedisLua) | [Lua scripting](https://taswar.zeytinsoft.com/redis-lua-scripting/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-lua-scripting) |
| 13 | Geospatial commands (with Ottawa open data) | [13.RedisGeo](classic/13.RedisGeo) | [GeoSpatial](https://taswar.zeytinsoft.com/redis-geospatial/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-geospatial) |
| 14 | ASP.NET Core Web API with Redis | [14.RedisAspDotNetCore](classic/14.RedisAspDotNetCore) | [Redis with ASP.NET Core Web API](https://taswar.zeytinsoft.com/redis-for-net-developers-redis-with-aspnetcore-webapi/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-for-net-developers-redis-with-aspnetcore-webapi) |

More in the classic series, without code samples: [Redis running in Docker](https://taswar.zeytinsoft.com/redis-running-in-docker/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-running-in-docker), [Redis password](https://taswar.zeytinsoft.com/redis-password/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-password), [Redis Sentinel](https://taswar.zeytinsoft.com/redis-sentinel/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-sentinel), [Redis in Azure](https://taswar.zeytinsoft.com/redis-running-in-azure/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-running-in-azure) and [Redis in AWS ElastiCache](https://taswar.zeytinsoft.com/redis-running-aws-elasticache/?utm_source=github&utm_medium=readme&utm_campaign=RedisForNetDevelopers&utm_content=redis-running-aws-elasticache).

To run a classic sample, open its `.sln` in Visual Studio and set `redis.connection` in `App.config` (or `appsettings.json` for the .NET Core ones) to your server, for example `localhost:6379`.

## Contributing

Fixes and suggestions are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md).

## License

- **Code** (everything in `src/`, `tests/` and `classic/`): [MIT](LICENSE) © Taswar Bhatti
- **Book text and images** (the chapter `.md` files and `images/`): [CC BY-NC 4.0](LICENSE-BOOK) © Taswar Bhatti
