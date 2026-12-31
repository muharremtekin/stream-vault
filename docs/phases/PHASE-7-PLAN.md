# StreamVault — Faz 7: Sağlamlaştırma Planı

> **Hedef:** Env ve config düzenini tek kaynağa indirmek, bugün sessizce bozuk olan akışları onarmak, güvenlik açıklarını kapatmak ve en sonda bunları CI ile korumak.
> **Ön koşul:** Faz 1-5 tamamlandı.
> **Dayanak:** 29 Aralık 2026 kod incelemesi ve [RULES.md](../rules/RULES.md).
> **Satır numaraları** `fe1c88e` commit'ine göredir. Görevler birleştikçe kayar; o zaman dosya ve sembol adıyla arayın.
> **Dosya yolları** her görevde ilk geçişte tam yazılır. Sonraki kısa adlar (`config.go:180` ya da yalnızca `:180`) aynı görevde geçen o dosyayı gösterir. `(yeni)` dosyanın henüz olmadığını belirtir.

---

## 0. Plan nasıl kullanılır?

Her görev tek bir PR'dır (Kural 10.3) ve kendi başına birleşebilir. Süre tahmini yok, yalnızca boyut var: **S** birkaç dosya, **M** bir servis içinde birkaç katman ya da birkaç serviste aynı değişiklik, **L** migration, yeni altyapı veya birden çok katman.

### 0.1 Uygulama sırası

| Aşama | Görevler | Neden bu sırada |
|---|---|---|
| A. Config | 1.1 → 1.2, 1.3, 1.4, 1.5 → 1.6 - 1.10 | Diğer paketler yeni config düzenine yazar |
| B. Güvenlik | 3.1 → 3.2; 3.3 → 2.10; 2.3 → 2.5 → 3.4; 3.5; 3.6 → 3.8; 3.7; 3.9; 3.10; 3.11 | En açık riskler önce kapanır |
| C. Event'ler | 4.1 → 4.2 → 4.3; 4.4; 4.5; 4.6 → 4.7 → 4.8; 4.9 → 4.10; 4.11 | Önce consumer, sonra producer |
| D. Web | 2.6, 2.7, 2.8, 2.9, 2.11 | 2.5 bittikten sonra birbirinden bağımsız |
| E. Dayanıklılık | 5.1 → 5.2; 5.3; 5.4; 5.5; 5.6; 5.7; 5.8; 5.9 → 5.10 | 5.5, 4.4'teki backfill'den sonra |
| F. Son işler | 5.11, 5.12, 2.4 → 5.13 | Consul, izleme temizliği, sürüm yükseltme |
| G. Test ve CI | 2.1 → 2.2 | Bilerek en sonda. `user-service` entegrasyon testleri o zamana kadar kırık kalır |

G'ye kadar CI yok. Her PR'dan önce dokunulan servisin birim testleri yerelde çalıştırılır.

**Vakit azsa:** 1.1 - 1.5, 3.1 - 3.3 ve 4.1 - 4.4. Bunlar config karmaşasını, girişsiz yazmayı, başkasının verisine erişimi ve kopuk catalog akışını bitirir.

### 0.2 Kararlar

| No | Karar | Dayanak |
|---|---|---|
| K1 | Her ayarın tek sahibi var: servis config dosyası (ortamdan bağımsız değer, `localhost`), `docker-compose.yml` (container adresleri), `docker-compose.override.yml` (geliştirme), `.env` (secret ve kişisel tercih) | Kural 1.3 |
| K2 | Go'da `config.yaml` zorunlu ve default'ların tek yeri. `SetDefault` kalkar | Kural 1.3 |
| K3 | .NET'te typed options, `ValidateOnStart`, kodda bağlantı veya secret fallback'i yok | Kural 1.1 |
| K4 | Zorunlu secret'lar compose'da `${VAR:?mesaj}` | Kural 1.1 |
| K5 | Container portları `docker-compose.yml`'de sabit yazılır. `*_SERVICE_PORT` ve `*_SERVICE_NAME` değişkenleri silinir | Kural 1.2 |
| K6 | JWT issuer her yerde `streamvault` | Kural 8.1 |
| K7 | Body'deki `eventType` `catalog.content.created` biçiminde. Routing key, exchange ve queue adları değişmez | Kural 3.3, 3.4 |
| K8 | Servisler JWT'yi yeniden doğrulamaz. Gateway sahte header'ları siler, backend portları yalnızca `127.0.0.1`'e açılır | Kural 8.2 |
| K9 | Ortak Go modülü veya .NET projesi yok. Yalnızca `proto/` paylaşılır; event örnekleri `proto/events/` altında durur | Kural 2.1 |
| K10 | En küçük doğru düzeltme tercih edilir. Ödeme sahte kalır | — |

Davranışı değiştiren üç seçim, istenirse başlamadan değiştirilebilir:

- **4.8:** İptal eden kullanıcı dönem sonuna kadar planını kullanır. API yanıtı bunu zaten vaat ediyor.
- **4.4:** Başarısız bir yeniden encode yayındaki videoya dokunmaz, içerik `Ready` kalır. İlk karar içeriği `Error` yapıyordu, 31 Aralık 2026'da değişti.
- **4.11:** gRPC silinmez. İlk gerçek kullanıcısı notification-service olur.

### 0.3 Neyin çalıştırıldığı

Plan yazılırken gerçekten denenenler:

- Beş Go modülünde `go vet` ve `go test`: geçti. .NET birim testleri: 143/143. Web `tsc`: temiz; ESLint: 4 hata, 25 uyarı.
- `user-service` entegrasyon testleri: 0/7. 2.1'deki düzeltme projenin bir kopyasında uygulandı: 7/7.
- 1.1'deki anchor ve `${VAR:?}` kalıbı ile 4.11'deki `additional_contexts`: `docker compose config` ile doğrulandı. Zorunlu değişken, profili kapalı bir serviste de hata veriyor.

Denenmeyenler: container'lar ayağa kaldırılmadı, Rust testleri çalıştırılmadı (yerelde `cargo` yok), aşağıdaki kod örnekleri derlenmedi.

**Mac geçişi (30 Aralık 2026):** `chore/apple-silicon` dalında. Go image'ları derleyen makinenin işlemcisine göre çıkıyor, script'ler macOS'taki bash 3.2 ve `sh` ile uyumlu hale getirildi. Windows'ta denenenler: beş Go servisi `linux/arm64` için derlendi, iki script sahte sunucuyla çalıştırıldı, public image'ların `arm64` sürümü olduğu registry'den doğrulandı.

**Mac'te ilk açılış (30 Aralık 2026):** M4, 16 GB, Docker Desktop 4.43.1. On image `arm64` için derlendi (Rust 5 dakika, diğerlerinin her biri 1 dakikadan kısa), 18 servis healthy. `test-e2e.sh` 40/40, `upload-test-video.sh` 20/20 (12 saniyelik 720p video), `test-streaming.sh` 23/23 geçti. Web'de giriş, profil ekranı, katalog, arama ve hesap sayfası headless Chrome ile açıldı. Denenmeyenler: `observability` profili, birim testleri, host'ta servis çalıştırma, tarayıcıda video oynatma.

- [x] `infrastructure/postgres/init.sh`: çalıştırma izni yoktu. macOS'ta ilk kurulum `Permission denied` ile yarıda kalıyor, `streamvault_recommendations` oluşmuyor ve `recommendation-service` sürekli yeniden başlıyordu. Dosya artık `755`; boş bir Postgres'te üç veritabanı da oluştu.

Tarama sırasında bulunan, Mac ile ilgisi olmayan ve F aşamasında düzeltilenler:

- [x] `services/encoding-service/Makefile`: `docker-build` yanlış build context veriyor, ilk `COPY`'de durur. Son argüman `.` olmalı.
- [x] `web/README.md`: adres `localhost:3000` yazıyor, doğrusu `3001`.
- [x] `observability/loki/loki-config.yml`: `retention_enabled: true` ama `retention_period` yok, log'lar hiç silinmiyor.
- [x] `.claude/settings.local.json` git'te duruyor, içinde süresi dolmuş bir JWT var. Kişisel dosya, git'ten çıkarılmalı.

### 0.4 Aynı dosyaya dokunan görevler

Bu görevleri paralel dallarda yürütmeyin:

- `docker-compose.yml`: 1.1, 1.7, 1.8, 4.11, 5.5, 5.10, 5.11, 5.12
- `gateway/internal/config/config.go`: 1.2, 3.9, 3.11, 5.6
- `gateway/internal/middleware/cors.go`: 3.8, 3.11
- `services/subscription-service/src/SubscriptionService.Application/Sagas/SubscriptionSaga.cs`, `services/subscription-service/src/SubscriptionService.Application/Sagas/ChangePlanSaga.cs`: 3.6, 3.8, 4.7
- `services/catalog-service/src/CatalogService.Infrastructure/Messaging/EncodingResultConsumer.cs`: 1.5, 4.4, 4.9, 5.3
- `services/user-service/src/UserService.Infrastructure/Messaging/SubscriptionSyncConsumer.cs`: 1.5, 4.6, 4.8, 5.3
- `web/src/lib/api/client.ts`: 2.5, 3.4

---

## 1. Env ve config düzeni

Kural: her ayarın tek sahibi var.

- Servis config dosyası: secret olmayan, ortamdan bağımsız değerler. Host'lar `localhost`.
- `docker-compose.yml`: container adresleri. Tekrar edenler YAML anchor.
- `docker-compose.override.yml`: sadece geliştirme (Development, debug log, `127.0.0.1` portları).
- `.env`: secret'lar ve kişisel tercihler.

Sıra: önce 1.1. Sonrakiler ayrı PR olarak gelebilir.

**Durum (29 Aralık 2026):** 1.1 - 1.10'un kodu yazıldı. Go testleri, .NET birim testleri ve `docker compose config` kontrolleri geçti. On imaj derlendi, sistem Docker'da sıfırdan açıldı. Paketin bütün kontrolleri tamam.

- [x] `docker compose --profile elasticsearch up -d --build`: bütün container'lar healthy, `scripts/test-e2e.sh` 37/37 geçti.
- [x] Encoding (1.4, 1.7) derlemesi ve testleri: `docker build --target test -f services/encoding-service/Dockerfile .` 45 test geçti, 15'i `#[ignore]` (önceden de öyleydi).
- [x] Mailpit'e e-posta düşüyor (1.8), `TRACING_ENABLED=true` ile Jaeger'da yedi servisin trace'i görünüyor (1.7).
- [x] `streaming-service` ve `encoding-service` trace'leri de Jaeger'da görünüyor (1.7).
- [x] `scripts/run-local.sh` ile `recommendation-service` ve `user-service` host'ta `ready` dönüyor (1.9).

Docker denemesinde çıkanlar:

- [x] `docker-compose.yml`: `minio/minio` ve `minio/mc` Docker Hub'dan ve Quay'den silinmiş. Yerlerine `pgsty/silo` ve `pgsty/mc` (`RELEASE.2026-12-16T00-00-00Z`) kondu; ayarlar, `init-buckets.sh` ve healthcheck değişmedi. Yükleme, encode ve gateway üzerinden segment indirme denendi.
- [x] `services/subscription-service/src/SubscriptionService.Infrastructure/Persistence/Repositories/InvoiceRepository.cs:71`: `nextval` sorgusunda `AS "Value"` eksikti, her abonelik isteği 422 dönüyordu.
- [x] Bu sorguya gerçek Postgres kullanan bir test yaz; birim testleri ilişkisel olmayan sağlayıcıyla çalıştığı için hatayı görmedi (2.1 ile birlikte).
- [x] `services/encoding-service/config.toml:50` ve `src/config.rs:76`: `telemetry.insecure` okunuyor ama hiçbir yerde kullanılmıyor, sil.
- [x] `scripts/upload-test-video.sh`: S3 düz kullanıcı/şifre kabul etmiyordu (400), istekler artık imzalı. Eşleşme bulunmayınca script yarıda kesilmiyor. 20/20 geçti.
- [x] `scripts/test-streaming.sh`: `login_as` token'ı bozuyor ve başarısız girişi saymıyordu; hazır film yanlış alanda (`status`) aranıyordu; variant ve segment adımları atlanıyordu. 23/23 geçti.
- [x] `scripts/test-search.sh:81`: aynı `login_as` hatası burada da vardı, 3.5 ile düzeldi.
- [x] Yüklenen videonun katalog durumu `NotUploaded` kalıyordu, 4.4'te düzeldi.
- [x] `docker-compose.yml` elasticsearch healthcheck'i cluster `red` iken de geçiyor. `search-service` bu yüzden açılışta bir kez çöküp yeniden başladı. `_cluster/health?wait_for_status=yellow&timeout=3s` kullan. Ayrı bir Elasticsearch bilerek `red` yapılarak denendi: eski komut geçti, yenisi 3 saniyede hata verdi.

### 1.1 Compose dosyaları ve `.env.example`

**Boyut:** M · **Dal:** `fix/platform/compose-env` · **Bağımlılık:** yok

**Sorun:** Adresler ve credential'lı URL'ler her serviste tekrar yazılıyor (`docker-compose.yml:213-506`). Altyapı portları tüm arayüzlere açık (`docker-compose.yml:12,33,52,179`). `Development` base dosyada (`docker-compose.yml:242,281,466`), Grafana'nın varsayılan şifresi var (`docker-compose.yml:670`).

**Yapılacaklar**
- [x] `docker-compose.yml:1` ve `docker-compose.override.yml:1`: `version:` satırını sil.
- [x] `docker-compose.yml`: tüm `environment` bloklarını map formuna çevir. `x-` anchor'ları ekle: RabbitMQ URL, Consul (`consul:8500` ve `http://consul:8500`), Mongo URL, MinIO endpoint/key/secret, JWT secret.
- [x] Secret'ların her kullanımında `${VAR:?...}`: `POSTGRES_PASSWORD`, `JWT_SECRET`, `RABBITMQ_PASS`, `MINIO_ACCESS_KEY`, `MINIO_SECRET_KEY`, `GRAFANA_ADMIN_PASSWORD`.
- [x] Koddaki ve yaml'daki her container adresini compose'a yaz. Gateway'e sekiz `GATEWAY_<AD>_SERVICE_URL` (beşi 1.2'ye kadar okunmaz). Go servislerine Redis, Mongo, MinIO, Elasticsearch, RabbitMQ, Consul adresleri. `GATEWAY_RATELIMIT_REDIS_URL` kalır.
- [x] .NET servislerinden `SERVICE_PORT`, `ServiceRegistration__*`, `Jwt__Issuer`, `Jwt__ExpiresInMinutes`, `Jwt__RefreshTokenExpirationDays`, `MongoDB__DatabaseName`, `RabbitMQ__QueueName` satırlarını sil. Değerler üç servisin `src/*.Api/appsettings.json` dosyasında aynı. Eksik olan `RabbitMQ:QueueName` değerini `services/catalog-service/src/CatalogService.Api/appsettings.json`'a ekle.
- [x] `ASPNETCORE_URLS`, `Service__Host` kalır. Portlar literal olur (8080, 5100, 5007), healthcheck'lerde de (`docker-compose.yml:266,303,486`).
- [x] `NOTIFICATION_MONGODB_DATABASE` ve `ENCODING_RABBITMQ__MAX_RETRIES` satırlarını sil (config dosyasında var). `MONGO_INITDB_DATABASE: streamvault_catalog` literal olur (`docker-compose.yml:32`).
- [x] `web`: runtime `NEXT_PUBLIC_*` bloğunu sil (`docker-compose.yml:537-539`). Build args kalır.
- [x] Gateway `8081` ve web `3001` dışındaki tüm `ports` girdilerini override'a `127.0.0.1:` önekiyle taşı: altyapı, observability, backend HTTP ve gRPC. Override'daki `web` bloğunu sil (`docker-compose.override.yml:63-65`). Override'da `${*_SERVICE_PORT}` yerine literal yaz (`:13,19,54`).
- [x] `ASPNETCORE_ENVIRONMENT: Development` sadece override'da; `subscription-service` için de ekle.
- [x] `.env.example`'ı aşağıdakiyle değiştir.

```yaml
x-rabbitmq-url: &rabbitmq-url amqp://${RABBITMQ_USER:-streamvault}:${RABBITMQ_PASS:?set RABBITMQ_PASS in .env}@rabbitmq:5672/%2f
x-consul-address: &consul-address consul:8500

services:
  search-service:
    environment:
      SEARCH_RABBITMQ_URL: *rabbitmq-url
      SEARCH_CONSUL_ADDRESS: *consul-address
      SEARCH_ELASTICSEARCH_URL: http://elasticsearch:9200
      SEARCH_REDIS_URL: redis://redis:6379/3
```

```bash
# Zorunlu secret'lar. Boş bırakılırsa compose başlamaz.
# URL ve connection string içinde kullanılır: URL-safe karakter seçin.
POSTGRES_PASSWORD=
# En az 32 byte.
JWT_SECRET=
# URL içinde kullanılır, URL-safe karakter seçin.
RABBITMQ_PASS=
MINIO_ACCESS_KEY=
# En az 8 karakter.
MINIO_SECRET_KEY=
# observability profili kapalıyken de gerekir.
GRAFANA_ADMIN_PASSWORD=

# Kullanıcı adları (opsiyonel)
POSTGRES_USER=streamvault
RABBITMQ_USER=streamvault

# Kişisel tercihler (opsiyonel)
# Arama için elasticsearch gerekir. İzleme için: elasticsearch,observability
COMPOSE_PROFILES=elasticsearch
ENCODING_MAX_CONCURRENT_JOBS=2
# Tarayıcıya gömülür (build sırasında). Secret koymayın.
# NEXT_PUBLIC_API_URL=http://localhost:8081
# NEXT_PUBLIC_WS_URL=ws://localhost:8081
```

`COMPOSE_PROFILES` satırı `/api/search` sorununu çözer: gateway bu yolu her zaman yönlendiriyor, ama `search-service` sadece `elasticsearch` profilinde.

Değişiklikten sonraki değişkenler (script'lerin `API_URL` gibi yardımcıları hariç):

| Değişken | Sahibi | Zorunlu | Okuyan |
|---|---|---|---|
| `POSTGRES_PASSWORD` | `.env` | evet | postgres, user, subscription, recommendation URL'leri |
| `JWT_SECRET` | `.env` | evet | gateway, user, notification |
| `RABBITMQ_PASS` | `.env` | evet | broker, rabbitmq-init, AMQP URL'leri |
| `MINIO_ACCESS_KEY`, `MINIO_SECRET_KEY` | `.env` | evet | minio, minio-init, streaming, encoding |
| `GRAFANA_ADMIN_PASSWORD` | `.env` | evet | grafana |
| `POSTGRES_USER`, `RABBITMQ_USER` | `.env` | hayır | yukarıdaki URL'ler |
| `COMPOSE_PROFILES` | `.env` | hayır | docker compose |
| `TRACING_ENABLED` (1.7) | `.env` | hayır | compose, `*_OTEL_ENABLED` değerleri |
| `ENCODING_MAX_CONCURRENT_JOBS` | `.env` | hayır | compose, encoding |
| `NEXT_PUBLIC_API_URL`, `NEXT_PUBLIC_WS_URL` | `.env` | hayır | web build |
| `GATEWAY_JWT_SECRET`, `Jwt__Secret`, `NOTIFICATION_JWT_SECRET` | compose | evet | gateway, user, notification |
| `GATEWAY_<8 servis>_SERVICE_URL`, `GATEWAY_RATELIMIT_REDIS_URL` | compose | hayır | gateway |
| `*_CONSUL_ADDRESS`, `ENCODING_CONSUL__ADDRESS`, `Consul__Address` | compose | hayır | tüm servisler |
| `*_RABBITMQ_URL`, `ENCODING_RABBITMQ__URL`, `RabbitMQ__ConnectionString` | compose | evet | RabbitMQ kullananlar |
| `ConnectionStrings__DefaultConnection`, `RECOMMENDATION_POSTGRES_URL` | compose | evet | user, subscription, recommendation |
| `MongoDB__ConnectionString`, `NOTIFICATION_MONGODB_URI` | compose | hayır | catalog, notification |
| `*_REDIS_URL`, `ENCODING_REDIS__URL` | compose | hayır | streaming, search, recommendation, encoding |
| `STREAMING_MINIO_*`, `ENCODING_MINIO__*` | compose | evet (key'ler) | streaming, encoding |
| `SEARCH_ELASTICSEARCH_URL` | compose | hayır | search |
| `ENCODING_ENCODING__MAX_CONCURRENT_JOBS` | compose | hayır | encoding |
| `*_OTEL_ENABLED`, `*_OTEL_ENDPOINT`, `ENCODING_TELEMETRY__*`, `OpenTelemetry__*` | compose | hayır | tüm servisler |
| `NOTIFICATION_SMTP_HOST`, `NOTIFICATION_SMTP_PORT` | compose | hayır | notification (1.8) |
| `ASPNETCORE_URLS`, `Service__Host` | compose | evet | .NET servisleri |
| `ASPNETCORE_ENVIRONMENT`, `*_LOGGING_LEVEL`, `ENCODING_LOGGING__*` | override | hayır | ilgili servis |

Silinenler: `*_SERVICE_NAME`, `*_SERVICE_PORT`, `REDIS_URL`, `CONSUL_ADDRESS`, `ELASTICSEARCH_URL`, `CATALOG_DATABASE_NAME`, `JWT_EXPIRES_IN_MINUTES`, `ENCODING_MAX_RETRIES`.

Sonraki görevler `SEED_DEMO_PASSWORD` (3.5, `.env`) ve `NOTIFICATION_USER_SERVICE_GRPC_ADDR` (4.11, compose) ekler.

Yerel veri: `.env`'e `GRAFANA_ADMIN_PASSWORD` ve `COMPOSE_PROFILES` eklenmeli. Mevcut `grafana_data` eski şifreyi tutar (`grafana cli admin reset-admin-password` ya da volume'u sil). `CATALOG_DATABASE_NAME` ile eski bir veritabanı adı kullanan varsa verisini taşımalı.

**Test:** `docker compose config -q` (dolu `.env` ile başarılı, bir secret boşken hata). `docker compose --profile elasticsearch --profile observability up -d --build`, sonra `scripts/test-e2e.sh`.

**Kabul:** Tüm container'lar healthy. `docker compose ps` çıktısında gateway ve web dışındaki portlar `127.0.0.1`. `docker-compose.yml`'de secret için default yok.

### 1.2 Gateway config loader

**Boyut:** M · **Dal:** `fix/gateway/config-loader` · **Bağımlılık:** 1.1

**Sorun:** Default'lar hem kodda hem yaml'da (`gateway/internal/config/config.go:108-133`, `gateway/config.yaml`) ve farklı (`issuer`, Redis host). Sekiz upstream'den sadece üçü env ile değişiyor (`config.go:155-159`). Kısa JWT secret kabul ediliyor (`config.go:184`).

**Yapılacaklar**
- [x] `gateway/internal/config/config.go:107-133`: tüm `SetDefault` çağrılarını sil. `config.go:145-151`: dosya yoksa hata dön.
- [x] `config.go:155-164`: listeyi yaml'daki `services` anahtarlarından üret.
- [x] `validate` (`config.go:180`): `jwt.secret` en az 32 byte; `jwt.issuer`, `ratelimit.redis_url`, her servisin `url`'i dolu (5.11 bu kontrolü kaldırır); timeout ve limitler pozitif. Sonradan eklenen key'ler de `SetDefault` almaz, yaml'a yazılır.
- [x] `gateway/config.yaml:13,16,21-42,90`: host'lar `localhost`, portlar aynı. Her key dosyada kalır, secret `""`. Viper `Unmarshal` sırasında env'i sadece bildiği key'lere uygular.

```go
for name := range v.GetStringMap("services") {
	env := "GATEWAY_" + strings.ToUpper(strings.ReplaceAll(name, "-", "_")) + "_URL"
	if err := v.BindEnv("services."+name+".url", env); err != nil {
		return nil, fmt.Errorf("binding %s: %w", env, err)
	}
}
```

İmaja gömülen yaml artık `localhost` gösterir. Container'da adresler sadece compose'dan gelir; env vermeden `docker run` bağlanamaz. Bu istenen davranış.

**Test:** `gateway/internal/config/config_test.go`: mevcut fixture'ı tamamla (secret 32 byte). Ekle: `Load_WithMissingConfigFile_ReturnsError`, `Load_WithShortJWTSecret_ReturnsError`, `Load_WithEveryServiceURLOverride_UsesEnvironment`, `Load_WithRepoConfigAndSecretEnv_Succeeds`. Komut: `go test ./...`.

**Kabul:** `GATEWAY_STREAMING_SERVICE_URL` etkili. `config.go` içinde `SetDefault` yok.

### 1.3 Dört Go servisinin config loader'ı

**Boyut:** M · **Dal:** `fix/<servis>/config-loader` (servis başına bir PR olabilir) · **Bağımlılık:** 1.1

**Sorun:** Her ayar iki yerde; yaml Docker host'larını taşıyor (`services/streaming-service/config.yaml:8,12,21,26`). Kodda sahte bir Postgres şifresi var (`services/recommendation-service/internal/config/config.go:77`). Secret'lar çoğunlukla doğrulanmıyor.

**Yapılacaklar**
- [x] `SetDefault` bloklarını sil, dosyayı zorunlu yap: `services/streaming-service/internal/config/config.go:81-126`, `services/search-service/internal/config/config.go:67-100`, `services/recommendation-service/internal/config/config.go:71-107`, `services/notification-service/internal/config/config.go:78-118`.
- [x] Dört `config.yaml`'da host'ları `localhost` yap (Consul, MinIO, Redis, RabbitMQ, Mongo, Elasticsearch, OTel). RabbitMQ: credential'sız `amqp://localhost:5672/%2f`. `services/recommendation-service/config.yaml:12` `""` kalır (şifre içerir).
- [x] Her struct alanının yaml'da key'i olduğunu kontrol et.
- [x] `validate`: hepsinde `rabbitmq.url`; streaming'de `minio.access_key` ve `secret_key`; recommendation'da `postgres.url`. Notification'daki JWT kontrolü kalır (`services/notification-service/internal/config/config.go:149-154`).

**Test:** Her serviste `internal/config/config_test.go` (üçünde (yeni)): `Load_WithRepoConfigAndSecretEnv_Succeeds`, `Load_WithMissingRequiredSecret_ReturnsError` (search hariç; onun zorunlu secret'ı yok), `Load_WithEnvOverride_UsesEnvironment`. `services/notification-service/internal/config/config_test.go` içindeki `validConfig()`'e `RabbitMQ.URL` ekle. Komut: `go test ./...`.

**Kabul:** Compose ile hepsi healthy. Eksik secret'ta servis açık bir hata ile kapanır.

### 1.4 Encoding (Rust) loader

**Boyut:** S · **Dal:** `fix/encoding-service/config-loader` · **Bağımlılık:** 1.1

**Sorun:** `services/encoding-service/src/config.rs:82-113` `services/encoding-service/config.toml`'un kopyası. Dosya opsiyonel (`config.rs:115`), boş MinIO key'i kabul ediliyor.

**Yapılacaklar**
- [x] `config.rs:81-113`: `set_default` satırlarını sil. `config.rs:115`: `required(true)`.
- [x] `config.rs:127` sonrası: `minio.access_key`, `minio.secret_key`, `rabbitmq.url`, `redis.url` boşsa `anyhow::bail!`.
- [x] `services/encoding-service/config.toml` host'ları zaten `localhost`; değişmez.
- [x] `services/encoding-service/src/api/handlers.rs:244` testi `config::load()` kullanıyor. Secret kontrolü yüzünden env ister; testte config'i elle kur ya da env ver.

**Test:** `config.rs` içine `load_with_empty_minio_secret_fails`; doğrulamayı ayrı `validate(&Config)` fonksiyonuna al ki env'e dokunmadan test edilsin. Komut: `cargo test`.

**Kabul:** `config.toml` yoksa ya da secret boşsa servis başlamaz.

### 1.5 .NET typed options

**Boyut:** L · **Dal:** `fix/platform/dotnet-options` (servis başına bir PR olabilir) · **Bağımlılık:** 1.1

**Sorun:** Ayarlar string key ile dağınık okunuyor ve sessizce `guest:guest@localhost`'a düşüyor (`services/user-service/src/UserService.Infrastructure/Messaging/RabbitMqPublisher.cs:22`). Süreler `int.Parse` ile okunuyor (`services/user-service/src/UserService.Infrastructure/Services/JwtTokenService.cs:40-41`).

**Yapılacaklar**
- [x] Her serviste `Infrastructure/Options/` (yeni): `RabbitMqOptions`; user'da `JwtOptions`; catalog'da `MongoDbOptions`. Üç servisin `src/*.Api/Program.cs` dosyasında bir kez bağla. `JwtOptions`: `Secret` `MinLength(32)`, `ExpiresInMinutes` `Range(1,60)`, `Issuer` ve `Audience` `Required`. Subscription'daki `OutboxProcessor` ve `SubscriptionRenewal` options'larına da `ValidateDataAnnotations().ValidateOnStart()` ekle (`services/subscription-service/src/SubscriptionService.Api/Program.cs:104-107`).
- [x] RabbitMQ fallback'lerini kaldır, `IOptions<RabbitMqOptions>` al:
  - `services/user-service/src/UserService.Infrastructure/Messaging/RabbitMqPublisher.cs:22`
  - `services/user-service/src/UserService.Infrastructure/Messaging/SubscriptionSyncConsumer.cs:31`
  - `services/user-service/src/UserService.Api/Health/RabbitMqHealthCheck.cs:15`
  - `services/catalog-service/src/CatalogService.Infrastructure/Messaging/RabbitMqPublisher.cs:25`
  - `services/catalog-service/src/CatalogService.Infrastructure/Messaging/EncodingResultConsumer.cs:30-33`
  - `services/subscription-service/src/SubscriptionService.Infrastructure/Services/RabbitMqPublisher.cs:23`
  - `services/subscription-service/src/SubscriptionService.Api/Health/RabbitMqHealthCheck.cs:15`
- [x] Mongo fallback'leri: `services/catalog-service/src/CatalogService.Infrastructure/DependencyInjection.cs:22-25`, `services/catalog-service/src/CatalogService.Api/Program.cs:99`.
- [x] Consul: `src/*.Infrastructure/Discovery/ConsulRegistrationSettings.cs:14-16` (üç .NET servisi) default'suz okusun, eksikse hata versin; `defaultName`/`defaultPort` parametreleri kalksın. `src/*.Api/Program.cs` içindeki `localhost:8500` ve `Consul:Host` fallback'leri silinsin (user `:168-170`, catalog `:92`, subscription `:115-117`).
- [x] `GetConnectionString("DefaultConnection")!` yerine `?? throw`.
- [x] `src/*.Api/appsettings.json`: üç serviste `RabbitMQ:ConnectionString` = `amqp://localhost:5672/%2f`. user ve catalog'a eklenir, subscription'da `guest:guest` silinir (`:14`).
- [x] `services/user-service/src/UserService.Api/Program.cs:128-129`: `jwtSecret` okumasını sil, `.AddJwtBearer()` parametresiz kalsın.
- [x] Catalog Infrastructure `IOptions<T>` için derlenmezse `Microsoft.Extensions.Options` 8.x paketi ekle.

```csharp
builder.Services.AddOptions<JwtOptions>()
    .BindConfiguration("Jwt")
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((bearer, jwt) =>
    {
        // mevcut TokenValidationParameters, değerler jwt.Value'dan
    });
```

**Test:** `JwtTokenServiceTests` ve `EncodingResultConsumerTests` `Options.Create(...)` kullanır. Üç `ConsulRegistrationSettingsTests`: `FromConfiguration` çağrısını yeni imzaya uydur, `FromConfiguration_WithMissingHost_Throws` ekle. `JwtOptions_WithShortSecret_FailsValidation`. Komut: her serviste birim test projesi için `dotnet test`. `user-service` entegrasyon testleri 2.1'e kadar kırık kalır; yalnızca derlenmeleri yeter.

**Kabul:** `src` altında `guest:guest` yok. Eksik ya da kısa secret'ta servis açılışta hangi alan olduğunu söyleyip kapanır.

### 1.6 JWT issuer `streamvault` ve `iat`

**Boyut:** S · **Dal:** `fix/platform/jwt-issuer` · **Bağımlılık:** 1.1

**Sorun:** Kural 8.1 issuer için `streamvault` diyor, servisler `StreamVault.UserService` kullanıyor. Kuralın zorunlu tuttuğu `iat` claim'i de yok (`services/user-service/src/UserService.Infrastructure/Services/JwtTokenService.cs:46-51`).

**Yapılacaklar** (hepsi tek PR)
- [x] `services/user-service/src/UserService.Api/appsettings.json:15`
- [x] `gateway/config.yaml:8`
- [x] `services/notification-service/config.yaml:31`
- [x] `services/notification-service/internal/config/config.go:97` (1.3 bitmediyse)
- [x] `services/notification-service/internal/auth/jwt_test.go:13`
- [x] `docker-compose.yml:247` satırı 1.1'de silinmiş olmalı.
- [x] `JwtTokenService.cs:46-51`: `new(JwtRegisteredClaimNames.Iat, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64)` ekle.

Eski access token'lar geçersiz olur; kullanıcı refresh ya da yeni login ile devam eder. Veri taşıma yok.

**Test:** `go test ./...` (gateway, notification), `dotnet test` (user; `GenerateAccessToken_Always_IncludesIssuedAt` ekle), `scripts/test-e2e.sh`.

**Kabul:** Yeni token'da `iss` = `streamvault` ve `iat` var; repo kodunda `StreamVault.UserService` issuer değeri kalmaz.

### 1.7 Tracing varsayılan olarak kapalı

**Boyut:** S · **Dal:** `fix/platform/tracing-toggle` · **Bağımlılık:** 1.1

**Sorun:** Tracing her zaman `jaeger`'a açık (`gateway/config.yaml:89-90`, `docker-compose.yml:255`), Jaeger ise `observability` profilinde. Düz başlatma export hatası üretir.

**Yapılacaklar**
- [x] Gateway ve dört Go `config.yaml`: `otel.enabled: false`. `services/encoding-service/config.toml` `[telemetry] enabled = false`.
- [x] `docker-compose.yml`: her servise `*_OTEL_ENABLED: ${TRACING_ENABLED:-false}` (Rust: `ENCODING_TELEMETRY__ENABLED`, .NET: `OpenTelemetry__Enabled`); endpoint'ler `jaeger` literal kalır.
- [x] `.env.example`: `TRACING_ENABLED=false` (not: observability profiliyle birlikte `true`).
- [x] .NET `src/*.Api/Program.cs` (user `:43-44`, catalog `:36-37`, subscription `:39-40`): `OpenTelemetry:Enabled` kontrol et. Aynı klasördeki `appsettings.json`'a `Enabled: false` ve `localhost:4317` ekle.
- [x] Rust HTTP exporter'ı (`services/encoding-service/src/telemetry.rs:20-23`) açıkken Jaeger'da trace görünüyor mu kontrol et. Programatik endpoint'e `/v1/traces` büyük olasılıkla eklenmiyor; görünmüyorsa endpoint'e ekle.

**Test:** `TRACING_ENABLED=false` ile loglarda export hatası yok. `true` + `observability` profiliyle Jaeger'da gateway ve servis trace'leri var.

**Kabul:** Yukarıdaki iki durum sağlanır.

### 1.8 SMTP ayarları ve Mailpit

**Boyut:** S · **Dal:** `fix/notification-service/smtp-config` · **Bağımlılık:** 1.1, 1.3

**Sorun:** SMTP adresi kodda sabit (`services/notification-service/cmd/notification/main.go:134`), gönderen de öyle (`services/notification-service/internal/dispatcher/email.go`). Container'dan e-posta çıkamaz.

**Yapılacaklar**
- [x] `services/notification-service/internal/config/config.go`: `SMTPConfig{Host, Port, From}`, üçü zorunlu. `services/notification-service/config.yaml`: `smtp: {host: localhost, port: 1025, from: noreply@streamvault.com}`. `services/notification-service/internal/config/config_test.go`'daki `validConfig()`'e `SMTP` ekle, yoksa mevcut test kırılır.
- [x] `main.go:134` ve `email.go` `NewEmailSender`: host, port, from config'den.
- [x] `docker-compose.yml`: `mailpit` servisi (`axllent/mailpit`, sabit sürüm tag'i, `restart`, limit, healthcheck `["CMD", "/mailpit", "readyz"]`) ve `NOTIFICATION_SMTP_HOST: mailpit`, `NOTIFICATION_SMTP_PORT: 1025`.
- [x] `docker-compose.yml:668-670` (grafana): `GF_SMTP_ENABLED: "true"`, `GF_SMTP_HOST: mailpit:1025`. Böylece alert e-postaları da Mailpit'e düşer.
- [x] Override: `127.0.0.1:8025:8025` ve `127.0.0.1:1025:1025`.

**Test:** `Load_WithEmptySMTPHost_ReturnsError`. Elle: abonelik oluştur, `http://localhost:8025`'te mail gör.

**Kabul:** E-posta Mailpit'e düşer. Alıcı adresi 4.11'de düzelir.

### 1.9 Servisi host'ta çalıştırma script'i

**Boyut:** S · **Dal:** `chore/run-local` · **Bağımlılık:** 1.2, 1.3, 1.4, 1.5

**Sorun:** Secret ve credential'lı URL'ler yaml'da yok; host'ta çalıştırmak için elle export gerekiyor.

**Yapılacaklar**
- [x] `scripts/run-local.sh` ve ortak `.env` okuyucusu `scripts/lib-env.sh`: `./scripts/run-local.sh <servis>`. `.env`'i yükler, secret'ları ve `localhost`'lu credential URL'lerini o servisin env adlarıyla export eder, `go run` / `dotnet run --no-launch-profile` / `cargo run` çağırır. Profil açık kalırsa `services/subscription-service/src/SubscriptionService.Api/Properties/launchSettings.json` portu ezer (subscription 5043).
- [x] .NET için `ASPNETCORE_ENVIRONMENT=Development` ve `ASPNETCORE_URLS` (8080, 5100, 5007) ver.
- [x] `gateway` için container'daki user ve catalog'a `GATEWAY_USER_SERVICE_URL=http://localhost:5001`, `GATEWAY_CATALOG_SERVICE_URL=http://localhost:5002` ver (dışarıdan verilmişse ezme). `GATEWAY_SERVER_PORT=8081` ver; 8080 host'taki user-service ile çakışır.
- [x] Encoding için ffmpeg PATH'te olmalı: `ENCODING_ENCODING__FFMPEG_PATH=ffmpeg`, `..FFPROBE_PATH=ffprobe`.
- [x] Başlığa not: önce `docker compose stop <servis>` (port çakışır). Container'daki gateway host'taki servise yönlenmez. Consul health check'i host'taki servise ulaşamaz; yönlendirmeyi etkilemez.

```bash
while IFS= read -r line; do
  line=${line%$'\r'}
  [[ $line =~ ^[A-Z_][A-Z0-9_]*= ]] && export "$line"
done < .env
```

**Test:** Git Bash'te `docker compose stop search-service && ./scripts/run-local.sh search-service`, sonra `curl localhost:5005/health/ready`.

**Kabul:** Bir Go ve bir .NET servisi host'ta `ready` döner.

### 1.10 Script'ler ve README

**Boyut:** S · **Dal:** `docs/env-setup` · **Bağımlılık:** 1.1

**Sorun:** Eski credential'lar varsayılıyor: `scripts/test-infrastructure.sh:14` (`password`), `scripts/upload-test-video.sh:27-28` (`minioadmin`), `scripts/generate-interactions.sh:9`, `README.md:130,132`. `README.md:289` var olmayan admin hesabını yazıyor (seed: `admin@streamvault.com`).

**Yapılacaklar**
- [x] Üç script: değerleri env'den, yoksa `.env`'den oku; fallback şifre yok. `generate-interactions.sh:9`: `POSTGRES_URL` default'undaki şifreyi `.env`'den kur (`:249,311` kullanıyor).
- [x] `README.md:95-135,289`: zorunlu secret listesi, `COMPOSE_PROFILES` (`--profile` bayrağı bunu ezer; observability için iki profili birlikte yaz), `TRACING_ENABLED`, MinIO/Grafana girişleri `.env`'den, Mailpit adresi, doğru admin hesabı, `run-local.sh`.

**Test:** Üç script temiz bir kurulumda ek export olmadan çalışır.

**Kabul:** README'deki adımlar sıfırdan izlendiğinde sistem açılır.

### Bu pakete almadıklarım

- Redis named volume: 5.5.
- Consul'ü gerçek resolver yapmak: 5.11.
- Seed admin şifresini config'e almak: 3.5. `X-User-*` temizliği: 3.1.
- `.env`'e rastgele secret üreten script: elle doldurmak yeterli.
- Bozuk Makefile docker hedefleri (encoding `docker-build`, user ve subscription `docker-run`): compose kullanılıyor, düşük değer.
- Repo kökünden yapılan build'ler için `.dockerignore`: yalnız build cache etkisi.
- Ortak config kütüphanesi: Kural 2.1 yasaklıyor.
- Docker secrets / Vault: yerel proje için gereksiz.

---

## 2. Testler, CI ve web hataları

Sıra: 2.3 web işlerinden önce girer. 2.1 ve 2.2 bütün planın en sonunda yapılır.

**Durum (30 Aralık 2026):** D aşamasının (2.6 - 2.9 ve 2.11) kodu `fix/platform/web` dalında. Testler geçti: web 103, catalog 111, encoding 48. Web lint 0 hata, `tsc` temiz. Mac'te Docker'da ve headless Chrome ile denendi. `test-e2e.sh` 40/40, `upload-test-video.sh` 20/20, `test-streaming.sh` 23/23, `test-search.sh` 32/32.

Tarayıcıda denenenler:

- [x] Yeni kayıt olan `Free` kullanıcı videoda 403 alıyor, abone oluyor (rol yaklaşık 5 saniyede geliyor) ve çıkış yapmadan videoyu oynatıyor. Plan yükseltmede de rol ve token yenileniyor (2.6).
- [x] `Jwt__ExpiresInMinutes: "1"` ile: duraklatılmış videoda süre doldu, indirilmemiş bir yere sarıldı. Parçalar 401 aldı, token bir kez yenilendi, video 2,7 saniyede oynadı. Oynarken süresi dolan video takılmadı, ama test videosu kısa olduğu için o sırada tamamı inmişti (2.7).
- [x] Geri tuşu ve hemen dönüş, oynatıcıdaki geri düğmesi, sekmeyi kapatma ve F5: dördünde de video 1 saniye farkla kaldığı yerden açılıyor. Başa sarıp çıkınca baştan açılıyor (2.8).
- [x] Film sayfasındaki `Science Fiction` bağlantısı dolu bir tür sayfası açıyor, dizi kartı `/series/{id}`'ye gidiyor (2.9).
- [x] Dört video birlikte yüklendi: liste 2 `queued`, 2 `processing` gösterdi ve sayfa yenilenmeden hepsi `completed` oldu. Kuyruk doluyken `encoding-service` durdurulup başlatıldı: dört iş de kuyruğa döndü ve tamamlandı, DLQ boş kaldı (2.11).

Bu aşamada bulunan ve düzeltilen:

- Kapak ve banner'lar hiç görünmüyordu: Next.js görselleri sunucuda işliyor ve ayarda tanımlı olmayan adresleri reddediyordu; kırık resim kalıyordu. `web/next.config.ts` `images.unoptimized`; yeni `web/src/components/ui/cover-image.tsx` görsel yüklenemezse içeriğin adını gösteriyor. Örnek içeriğin `cdn.streamvault.io` adresleri gerçek değil, bu yüzden örneklerde kapak yerine ad görünür.
- hls.js 401 alan parçayı kendi içinde yaklaşık 30 saniye yeniden deniyor, token ancak ondan sonra yenileniyordu. Artık ilk 401'de yenileniyor (2.7).

Bulunan ve açık kalan:

- [x] Aynı içeriğe daha düşük çözünürlüklü bir video yeniden yüklenince eski kalite klasörleri MinIO'da kalıyor (`services/encoding-service/src/pipeline/uploader.rs`). Manifest klasörleri listelediği için oynatıcıya eski ve yeni video birlikte sunuluyor. Yükleme bitince eski dosyalar siliniyor. Yüklemeler sırayla yapılıyor, yoksa aynı içeriğin iki işi birbirinin dosyalarını silerdi. Tarayıcı eski parçaları 24 saat sakladığı için `segment.go` artık `Cache-Control: no-cache` gönderiyor.
- [x] `services/streaming-service/internal/handler/info.go`: `durationSeconds` videonun süresini değil, encode'un kaç saniye sürdüğünü dönüyor. Web bu alanı göstermiyor. Değeri `encoding-service` yanlış gönderiyordu, orada düzeldi; katalogdaki süre de artık doğru. Önceden yüklenmiş videolarda eski değer, video yeniden yüklenene kadar kalır.
- [x] Aynı içeriğe iki video peş peşe yüklenirse son yüklenen değil, encode'u son biten kalıyordu. Artık son yüklenen kalır: `uploader.rs` yayındaki videonun işini hatırlar, daha eski bir iş biterse dosyalara dokunmaz. O iş `cancelled` olur ve sonuç event'i göndermez. Yeni yüklemenin encode'u başarısız olursa eski video yayında kalır (4.4). Bilinen sınırlar, hepsini yeniden yüklemek düzeltir: (1) Eski iş yarıda kesilip yeniden denenirse artık yeni dosyayı indirir, o dosya bozuksa eski video geri gelmez. (2) Yeni videonun dosyaları MinIO'ya yazılırken depo kalıcı olarak erişilemez olursa eski ve yeni dosyalar karışık kalır. (3) Eski işin sonuç event'i RabbitMQ hatasıyla gecikip yenisinden sonra varırsa süre ve kalite bilgisi eski videodan kalır, oynayan video doğrudur.

### 2.1 user-service entegrasyon testlerini düzelt

**Boyut:** S · **Dal:** `fix/user-service/integration-test-config` · **Bağımlılık:** 1.5, 3.3, 3.4 (en sonda)

**Sorun:** 7 testin 7'si 500 alıyor, çünkü `Jwt:Secret` boş (`services/user-service/src/UserService.Api/appsettings.json:14`, IDX10703). Factory secret vermiyor (`services/user-service/tests/UserService.IntegrationTests/CustomWebApplicationFactory.cs:11-48`). Testler gerçek RabbitMQ'ya bağlanan servisleri de ayakta bırakıyor (Kural 9.2).

**Yapılacaklar**
- [x] `CustomWebApplicationFactory.cs:11`: `builder.UseSetting("Jwt:Secret", ...)` ile en az 32 byte'lık test değeri ver. `ConfigureAppConfiguration` yetmez: `services/user-service/src/UserService.Api/Program.cs:128` secret'ı host kurulmadan okuyor.
- [x] Aynı dosya: `IRabbitMqPublisher` yerine no-op fake koy. `SubscriptionSyncConsumer` kaydını `ImplementationType` ile bulup sil. Tüm `IHostedService` kayıtlarını silme; web host da öyle kayıtlı.
- [x] 1.5'in zorunlu kıldığı ayarları (`RabbitMQ:ConnectionString`, `Jwt:*`) da aynı yerde ver.
- [x] 3.3 ve 3.4'ün HTTP testlerini burada yaz: `services/user-service/tests/UserService.IntegrationTests/ProfileControllerTests.cs` (yeni), `services/user-service/tests/UserService.IntegrationTests/WatchlistControllerTests.cs` (yeni) ve `services/user-service/tests/UserService.IntegrationTests/AuthControllerTests.cs:91-105`. Test adları o görevlerde yazılı.

**Test:** `dotnet test services/user-service/UserService.sln`, ortam değişkeni vermeden.

**Kabul:** Eski 7 test ve yeni HTTP testleri geçer. `Jwt__Secret` tanımlı olmasa da geçer.

**Yapılırken değişenler**
- Sonuç 12/12: eski 7 test ve 5 yeni HTTP testi.
- Fabrika yalnızca `Jwt:Secret` veriyor. Diğer zorunlu ayarlar (`Jwt:Issuer`, `Jwt:Audience`, `RabbitMQ:ConnectionString`) `appsettings.json`'da zaten var.
- Testlerin RabbitMQ'ya bağlanmadığı, bağlantı sayan sahte bir sunucuyla denendi: eski fabrika 1 bağlantı, yenisi 0.
- Yeni testlerin koruduğu beş davranış bir kopyada birlikte bozuldu; beş yeni testin beşi de hata verdi.
- Başarılı silme burada denenmiyor: `ExecuteDeleteAsync` EF InMemory'de çalışmıyor.
- Fatura numarası sorgusunun gerçek Postgres testi (1. bölümün başındaki madde) Testcontainers ile yazıldı: `services/subscription-service/tests/SubscriptionService.UnitTests/Integration/InvoiceRepositoryPostgresTests.cs`. Migration'ları da boş bir Postgres'te çalıştırıyor. Bu test projesi artık açık bir Docker istiyor.

### 2.2 GitHub Actions CI

**Boyut:** M · **Dal:** `chore/ci-pipeline` · **Bağımlılık:** 2.1

**Sorun:** `.github/workflows` boş ve git'te yok. Kırık testler bu yüzden fark edilmedi.

**Yapılacaklar**
- [x] `.github/workflows/ci.yml` (yeni), aşağıdaki içerikle.
- [x] Rust testleri hiç çalıştırılmadı. İlk koşuda kırılan olursa aynı PR'da düzelt.

```yaml
name: ci
on:
  pull_request:
  push:
    branches: [main]
permissions:
  contents: read
jobs:
  go:
    runs-on: ubuntu-latest
    strategy:
      fail-fast: false
      matrix:
        module: [gateway, services/streaming-service, services/search-service,
                 services/recommendation-service, services/notification-service]
    defaults: { run: { working-directory: "${{ matrix.module }}" } }
    steps:
      - uses: actions/checkout@v5
      - uses: actions/setup-go@v6
        with:
          go-version-file: ${{ matrix.module }}/go.mod
          cache-dependency-path: ${{ matrix.module }}/go.sum
      - run: go vet ./...
      - run: go test ./...
  dotnet:
    runs-on: ubuntu-latest
    strategy:
      fail-fast: false
      matrix:
        service: [user-service, catalog-service, subscription-service]
    steps:
      - uses: actions/checkout@v5
      - uses: actions/setup-dotnet@v5
        with: { dotnet-version: 10.0.x }
      - run: dotnet test *.sln
        working-directory: services/${{ matrix.service }}
  rust:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v5
      - uses: dtolnay/rust-toolchain@1.93
      - run: sudo apt-get update && sudo apt-get install -y protobuf-compiler
      - run: cp -r proto services/encoding-service/proto   # build.rs crate içinde proto/ arıyor
      - uses: Swatinem/rust-cache@v2
        with: { workspaces: services/encoding-service }
      - run: cargo test --locked
        working-directory: services/encoding-service
  web:
    runs-on: ubuntu-latest
    defaults: { run: { working-directory: web } }
    steps:
      - uses: actions/checkout@v5
      - uses: actions/setup-node@v6
        with: { node-version: 24, cache: npm, cache-dependency-path: web/package-lock.json }
      - run: npm ci
      - run: npm run lint
      - run: npm test
      - run: npm run build
      - run: npx tsc --noEmit   # build'den sonra: next-env.d.ts .next/types ister
  compose:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v5
      - run: sed -E 's/^([A-Z0-9_]+)=$/\1=ci-dummy-0123456789012345678901234567/' .env.example > ci.env
      - run: docker compose --env-file ci.env --profile elasticsearch --profile observability config --quiet
```

**Not:** `services/encoding-service/Cargo.lock` güncel değil, `redis` paketi içinde yok. Depodan temiz çekince `cargo test --locked` başarısız olur; Docker derlemesi dosyayı imajın içinde güncellediği için bunu gizliyor. Bu iş eklenmeden önce dosyayı güncelle.

**Test:** PR açınca tüm job'lar koşar.

**Kabul:** Her adım yeşil. `.env.example`'da eksik bir zorunlu değişken (1.1, `${VAR:?}`) compose job'ını kırar.

**Yapılırken değişenler**
- Action sürümleri güncellendi: `checkout@v7`, `setup-go@v7`, `setup-dotnet@v6`, `setup-node@v7`.
- `libprotobuf-dev` açıkça kuruluyor. `timestamp.proto` bu pakette; Ubuntu onu `protobuf-compiler` için yalnızca öneriyor.
- Rust job'ı bir Redis container'ı açıp `--include-ignored` ile çalışıyor. Yoksa Redis isteyen 14 test CI'da hiç koşmazdı.
- Redis isteyen iki Rust testi aynı iş kimliğini kullanıyordu ve paralel çalışınca birbirini bozabiliyordu. Servisin küçültülmüş bir kopyasında 1000 koşuda 1-6 hata çıktı; servisin kendisinde 600 koşuda görülmedi. Birine ayrı kimlik verildi.
- `global.json` (yeni) .NET SDK 10'u seçiyor. GitHub'ın makinesinde SDK 11 de kurulu ve bu dosya olmadan `dotnet` onu kullanır.
- `Cargo.lock`'a eksik 6 paket (`redis` ve bağımlılıkları) eklendi, var olan sürümler değişmedi.
- Rust testleri önceki aşamalarda Alpine'de çalıştırılmıştı. Ubuntu 26.04'te de geçti (83/83).
- Push'tan önce her job'ın komutları temiz bir kopyada, Linux container'larında (arm64) ve CI'daki dil sürümleriyle denendi; compose job'ı Mac'te. Action adımları ve x64 yalnızca GitHub'da denenebilir.

### 2.3 Web lint hataları ve Vitest kurulumu

**Boyut:** S · **Dal:** `fix/web/lint-and-vitest` · **Bağımlılık:** yok

**Sorun:** ESLint 4 hata veriyor. FRONTEND-RULES 12 Vitest + React Testing Library istiyor, ama `web/package.json:10` yalnızca `node --test` ile tek dosya çalıştırıyor.

**Yapılacaklar**
- [x] `web/src/app/error.tsx:28-33`: `<a href="/">` yerine `next/link` `Link`.
- [x] `web/src/components/admin/cast-input.tsx:28-38`: render sırasında ref okumayı kaldır. Key'leri `useState` dizisinde tut; ekleme ve silmede diziyi de güncelle (`:40-46`). Form sonradan dolarsa index'e düş.
- [x] `web/src/components/notification/notification-item.tsx:22,48`: `<Icon />` yerine `createElement(getNotificationIcon(notification.type), { className })`.
- [x] `web/src/lib/hooks/use-hls-player.ts:35-36,46`: effect içindeki senkron `setState`'leri kaldır. Durumu `{ url, isReady, error }` olarak tut; `url !== manifestUrl` ise hazır değil say. `unsupported` render'da türetilsin.
- [x] `web/package.json`: `vitest`, `@testing-library/react`, `@testing-library/dom`, `jsdom`, `@vitejs/plugin-react` ekle; `test` = `vitest run`. `web/vitest.config.ts` (yeni) `jsdom` ortamını ve `@/` alias'ını tanımlar. `web/src/lib/utils/episode-content-id.test.mjs` Vitest'e taşınır.

**Test:** `npm run lint && npm test && npm run build`.

**Kabul:** Lint 0 hata verir. CI'da 2.2 ile zorunlu olur. Uyarılar bu görevde kalabilir.

### 2.4 .NET paket sürümlerini sabitle

**Boyut:** S · **Dal:** `chore/pin-dotnet-packages` · **Bağımlılık:** yok

**Sorun:** Sürümler `8.0.*` gibi yüzen. subscription UnitTests'te EF Core Relational 8.0.11 ile 8.0.34 çakışıyor (MSB3277).

**Yapılacaklar**
- [x] `services/{user,catalog,subscription}-service/**/*.csproj`: `*` içeren her sürümü `dotnet list package --include-transitive` çıktısındaki çözülen sürümle değiştir. Ortak props dosyası açma (Kural 2.1).
- [x] `services/subscription-service/src/SubscriptionService.Infrastructure/SubscriptionService.Infrastructure.csproj:11`: `Microsoft.EntityFrameworkCore.Relational` referansını EF Core ile aynı sürümde açıkça ekle.

**Test:** Üç solution için `dotnet test`.

**Kabul:** MSB3277 yok. csproj dosyalarında `*` sürüm yok.

**Yapılırken değişenler**
- Sürümler önce .NET 8'de çözülen değerlere sabitlendi, sonra 5.13'te yükseltildi. İkisi ayrı commit.

### 2.5 Refresh başarısız olunca oluşan yönlendirme döngüsü

**Boyut:** S · **Dal:** `fix/web/auth-cookie-sync` · **Bağımlılık:** 2.3

**Sorun:** Interceptor `logout()` çağırıyor ama cookie kalıyor (`web/src/lib/api/client.ts:131-135`). `web/src/proxy.ts:13-15` cookie görünce `/login`'i `/browse`'a atıyor. Refresh sonrası cookie de güncellenmiyor.

**Yapılacaklar**
- [x] `web/src/lib/stores/auth-store.ts:44-58`: `setAuth` ve `setTokens` cookie yazsın, `logout` silsin. `web/src/lib/hooks/use-auth.ts:22,30,35` içindeki ayrı cookie çağrılarını kaldır.
- [x] `web/src/lib/utils/cookies.ts:2,9,14`: kimsenin okumadığı refresh cookie'sini artık yazma. Eski cookie'yi silen satır kalsın.
- [x] `web/src/lib/api/client.ts:78-140`: refresh'i tek uçuşlu `refreshSession(): Promise<string>` olarak dışa aç. 2.6 ve 2.7 bunu kullanır. Refresh token tek kullanımlık, ikinci paralel çağrı oturumu düşürür. Sekmeler Web Locks ile sıraya girer ve `storage` olayıyla birbirini izler; bu sırada çıkış yapıldıysa sonuç atılır. Oturum yalnızca sunucu token'ı reddederse (400, 401) kapanır; 429, 5xx ve ağ hatasında açık kalır.
- [x] Aynı dosya `:70`: `/api/auth/login`, `register`, `refresh` 401'lerinde refresh deneme. 3.4 yanlış parolayı 401 yapınca gerekli olur.
- [x] `client.ts` ve `web/src/lib/api/streaming.ts:64` içindeki `require('@/lib/stores/auth-store')` çağrılarını statik `import` yap. `auth-store` client'ı import etmiyor, döngü yok. Vitest `require` içinde `@/` alias'ını çözemez.

```ts
let pending: Promise<string> | null = null;
export function refreshSession(): Promise<string> {
  pending ??= doRefresh().finally(() => { pending = null; });
  return pending; // doRefresh: axios.post + setTokens, token döner
}
```

**Test:** `web/src/lib/api/client.test.ts` (yeni): `Refresh — reddedilen token — cookie silinir`, `Refresh — paralel iki çağrı — tek istek`.

**Kabul:** localStorage'daki refresh token bozulunca kullanıcı `/login`'de kalır.

### 2.6 Abonelik sonrası eski rol

**Boyut:** S · **Dal:** `fix/web/refresh-role-after-subscribe` · **Bağımlılık:** 2.5

**Sorun:** Mutation'lar yalnızca query'leri yeniliyor (`web/src/lib/hooks/use-subscription.ts:46-65`). JWT eski rolü taşıdığı için streaming 403 veriyor (`services/streaming-service/internal/middleware/subscription.go:12-26`).

**Yapılacaklar**
- [x] `web/src/lib/api/auth.ts`: `getCurrentUser()` (`GET /api/users/me`) ekle.
- [x] `web/src/lib/hooks/use-subscription.ts`: subscribe, changePlan, cancel sonrası beklenen rol gelene kadar `/me`'yi sınırlı sayıda sorgula (rol RabbitMQ ile eşitleniyor), sonra `refreshSession()` çağır ve store'daki `user` ile `subscriptionTier`'ı güncelle.
- [x] Süre dolarsa yine refresh et ve kullanıcıya "birazdan güncellenecek" mesajı göster (`web/messages/en.json`, `web/messages/tr.json`).
- [x] 4.8 iptali dönem sonuna erteleyince cancel'da rol beklenmez; sadece refresh kalır.

**Test:** `web/src/lib/hooks/use-subscription.test.ts` (yeni): `Subscribe — rol güncellenince — token yenilenir`.

**Kabul:** Free kullanıcı abone olduktan sonra çıkış yapmadan videoyu oynatır.

### 2.7 HLS player token'ı bir kez alıyor

**Boyut:** S · **Dal:** `fix/web/hls-token-refresh` · **Bağımlılık:** 2.3, 2.5

**Sorun:** Token effect başında okunup closure'da kalıyor (`web/src/lib/hooks/use-hls-player.ts:50-59`). Süre dolunca segmentler 401 alıyor ve `:72-73` sonsuza kadar `startLoad()` deniyor.

**Yapılacaklar**
- [x] `use-hls-player.ts:54-58`: token'ı `xhrSetup` içinde her istekte store'dan oku.
- [x] `:69-81`: `data.response?.code === 401` ise `refreshSession()` sonrası devam et. Manifest yüklenemediyse `loadSource`, aksi halde `startLoad`.
- [x] Ağ hatasında en çok 3 deneme yap, sonra `fatal` göster. Başarılı fragment sayacı sıfırlar.

**Test:** `web/src/lib/hooks/use-hls-player.test.ts` (yeni, `hls.js` mock): `Segment — 401 — token yenilenip devam eder`.

**Kabul:** Override'da geçici olarak `Jwt__ExpiresInMinutes: "1"` verilince oynatma bir dakikadan sonra da sürer.

### 2.8 Player'dan çıkarken ilerleme kaydedilmiyor

**Boyut:** S · **Dal:** `fix/web/save-progress-on-exit` · **Bağımlılık:** 2.3

**Sorun:** Unmount effect'i ilk render'ın closure'ını çağırıyor; orada `duration` 0 (`web/src/lib/hooks/use-player.ts:24-25,59-64`). Ayrıca parent'taki `reset()` (`web/src/components/player/video-player.tsx:96-99`) store'u sıfırlıyor, bu yüzden çıkışta store okumak da yetmez.

**Yapılacaklar**
- [x] `use-player.ts`: `usePlayerStore.subscribe` ile son geçerli (`> 0`) konum ve süreyi ref'te tut. Kayıt bu ref'i okusun; cleanup `contentId`'ye bağlı olsun.
- [x] `web/src/lib/api/streaming.ts`: `fetch(..., { keepalive: true })` kullanan `saveProgressOnExit` ekle. `web/src/components/player/progress-tracker.tsx:28-37` `beforeunload`'da bunu kullansın.
- [x] `progress-tracker.tsx:20-25`: resume seek'i içerik başına bir kez yap; refetch videoyu geri sarmasın.

**Test:** `web/src/lib/hooks/use-player.test.ts` (yeni): `Unmount — store sıfırlanmış — son konum kaydedilir`.

**Kabul:** Geri tuşuyla veya sekmeyi kapatarak çıkınca video bırakılan yerden (birkaç saniye farkla) açılır.

### 2.9 Genre sayfası olmayan endpoint'i çağırıyor

**Boyut:** S · **Dal:** `fix/web/genre-content-endpoint` · **Bağımlılık:** 2.3

**Sorun:** Üç ayrı hata var. Seed script içeriğe Türkçe slug yazıyor (`bilim-kurgu`, `scripts/seed-catalog.sh`), filtre ise İngilizce genre adıyla arıyor (`services/catalog-service/src/CatalogService.Application/Queries/GetByGenre/GetByGenreHandler.cs`, `services/catalog-service/src/CatalogService.Infrastructure/Seed/CatalogSeeder.cs:40-56`). Web `/genres/{slug}/content` çağırıyor (`web/src/lib/api/catalog.ts:47-56`). Backend'de yalnızca `/genres/{slug}` var ve `{ genre, content }` dönüyor (`services/catalog-service/src/CatalogService.Api/Controllers/GenresController.cs:64-97`). Ayrıca `contentType` sayı olarak serialize ediliyor, web ise `'Series'` bekliyor (`web/src/components/browse/content-card.tsx:39`).

**Yapılacaklar**
- [x] `catalog.ts:47-56`: URL'yi `/api/catalog/genres/${slug}` yap, `response.data.content` döndür.
- [x] `services/catalog-service/src/CatalogService.Domain/Enums/ContentType.cs`: `[JsonConverter(typeof(JsonStringEnumConverter))]` ekle (`services/catalog-service/src/CatalogService.Domain/Enums/MaturityRating.cs:5` gibi).
- [x] `scripts/seed-catalog.sh` ve `scripts/test-search.sh:405`: `genres` değerlerini seed'deki adlara çevir (`bilim-kurgu` → `Science Fiction`, `dram` → `Drama` vb.).
- [x] Mevcut lokal veride eski değerler kalır: `movies` ve `series` içindeki `genres` alanını güncelle veya bu iki collection'ı silip yeniden seed et. (Mac'teki veri `CatalogSeeder`'dan geldiği için adlar zaten İngilizceydi.)
- [x] Web tür bağlantısını addan üretiyor (`Science Fiction` → `science-fiction`), seed'deki slug ise `sci-fi` idi; sayfa boş açılıyordu. `CatalogSeeder.cs`'te slug `science-fiction` oldu. Seeder dolu veritabanına yazmadığı için eski veride bir kez: `db.genres.updateOne({ slug: 'sci-fi' }, { $set: { slug: 'science-fiction' } })`.

**Test:** `services/catalog-service/tests/CatalogService.UnitTests`: `SerializeContentSummary_WithSeries_ReturnsStringContentType`.

**Kabul:** Genre sayfası listeyi gösterir; dizi kartı `/series/{id}`'ye gider.

### 2.10 Profil düzenleme ve silme (web tarafı)

**Boyut:** S · **Dal:** `fix/web/profile-edit-delete` · **Bağımlılık:** 2.3, 3.3 (backend)

**Sorun:** `web/src/lib/api/auth.ts:53-63` PUT ve DELETE çağırıyor. `services/user-service/src/UserService.Api/Controllers/ProfileController.cs:26-56`'da yalnızca GET ve POST var. Endpoint'ler 3.3'te sahiplik kontrolüyle eklenir: PUT 200 `ProfileDto`, DELETE 204, başkasının profili 404.

**Yapılacaklar**
- [x] `web/src/lib/hooks/use-profile.ts:48-61`: düzenlenen profil aktifse store'daki `activeProfile`'ı güncelle; silinen aktifse temizle. Yoksa eski `X-Profile-Id` gönderilmeye devam eder.

**Test:** `web/src/lib/hooks/use-profile.test.ts` (yeni): `Silme — aktif profil — seçim temizlenir`.

**Kabul:** Account ekranında düzenleme ve silme hatasız çalışır.

### 2.11 Encoding job durum sözlüğü

**Boyut:** S · **Dal:** `fix/web/encoding-status-values` · **Bağımlılık:** 2.3

**Sorun:** Servis `queued` ve `cancelled` dönüyor (`services/encoding-service/src/domain/status.rs:7-13`), web `pending` bekliyor. Kuyruktaki job'ın çevirisi yok ve liste yenilenmiyor (`web/src/lib/hooks/use-admin.ts:65,78`). Catalog `videoStatus` sorunu 4.4'te.

**Yapılacaklar**
- [x] `web/src/lib/types/encoding.ts:15,37-49`: `status` tipini `queued | processing | completed | failed | cancelled` yap, map'leri güncelle.
- [x] `use-admin.ts:65,78`, `web/src/components/admin/encoding-status.tsx:17`, `web/src/components/admin/recent-jobs.tsx:14-19`: `pending` yerine `queued`, `cancelled` ekle.
- [x] `web/messages/en.json`, `web/messages/tr.json` (`admin.encoding`): `queued`, `cancelled` ekle, `pending` sil.
- [x] `web/src/lib/types/streaming.ts:12`: tipi `'Ready' | 'Pending'` yap (`services/streaming-service/internal/handler/info.go:54`). `web/src/components/player/video-player.tsx:130-136` ölü dalını sil; `Pending` mevcut `notReady` mesajını gösterir.
- [x] Servis `queued` durumunu hiç yazmıyordu: kayıt ancak iş başlayınca oluşuyor, sıradaki işler listede görünmüyordu. `services/encoding-service/src/messaging/consumer.rs`: iş boş yer beklemeden önce `mark_queued` çağrılır, `orchestrator.rs` onu `queued` olarak kaydeder. `services/encoding-service/config.toml`: `prefetch` 2 → 10 (aynı anda çalışan iş sayısı yine 2). Bekleyen mesajlar onaysız durduğu için 5.10'daki `consumer-timeout` policy'si buraya alındı. Servis kapanırken veya bağlantı kopunca yalnız çalışan işler biter, bekleyenler kuyruğa döner.

**Test:** `npx tsc --noEmit`; `web/src/components/admin/encoding-status.test.tsx` (yeni): `Liste — queued job — çeviri görünür`.

**Kabul:** Yeni yüklenen video "Queued" görünür ve liste kendiliğinden yenilenir.

### Bu pakete almadıklarım
- HttpOnly cookie ve WebSocket ticket: auth akışını değiştirir, güvenlik konusu.
- OpenAPI'dan client üretimi: öğrenme projesi için fazla iş.
- Gateway üzerinden uçtan uca smoke test: tüm stack ister, CI'ı yavaşlatır.
- 25 lint uyarısı: davranışı etkilemiyor.
- Native HLS (hls.js'siz Safari) header gönderemiyor: dar durum.
- Genre sorgusu tüm kayıtları belleğe alıyor (Kural 12.2): veri küçük.
- Node ve .NET sürüm yükseltme: 5.13.

---

## 3. Güvenlik

Backend portlarını başka makinelere kapatan iş 1.1'dedir (`127.0.0.1` bağlama). Aşağıdaki header güveni ona dayanır (K8).

**Durum (30 Aralık 2026):** 3.1 - 3.11 ile 2.3, 2.5 ve 2.10'un kodu `fix/platform/security` dalında, görev başına bir commit (3.7 servis başına, inceleme düzeltmeleri ayrı). Birim testleri geçti: gateway, streaming, catalog 100, subscription 101, user 60, web 53. Web lint 0 hata, `next build` temiz. Docker'da ayrı ve boş bir compose projesinde denendi (`docker compose -p`). Mevcut volume'lar yeni sürümle henüz açılmadı; migration'lar onların kopyasında çalıştı.

Docker'da denenenler:

- [x] Migration'lar gerçek Postgres'te: `HashRefreshTokens`, `ScrubCardNumberFromSagaStates`, `AddDuplicateChargeGuards`. Üçü de veri siler ya da değiştirir ve geri alınamaz: herkes bir kez yeniden giriş yapar, `PendingPayment` abonelikler `Failed`, fazla `Active` abonelikler `Cancelled` olur.
- [x] Aynı anda iki abonelik isteği ve aynı anahtarla iki plan değişikliği: tek ücret, diğeri 409 (3.8).
- [x] Katalog yazma 401, 403, 201; sahte `X-User-*` header'ı; başka kullanıcının profil ve listesi 404 (3.1 - 3.3).
- [x] Yanlış şifre 401, logout sonrası refresh 401, limit dolunca giriş 429 (3.4, 3.9).
- [x] Override'sız açılışta seed hesabı oluşmuyor (3.5). Script'ler yeni şifre ve giriş limitiyle çalışıyor; kalan hatalar aşağıda.
- [x] Basic token ile `4k` 403, `720p` 200; bilinmeyen origin'e CORS header'ı dönmüyor (3.10, 3.11).
- [x] Tarayıcıda: video oynatma, admin cast formu, bildirim ikonları, çıkış, profil düzenleme ve silme, kart formu, bozuk refresh token ile `/login`'de kalma.

Script'lerde kalan ve bu aşamadan gelmeyen hatalar:

- [x] `scripts/test-search.sh`: yeni film arama dizinine düşmüyordu. 4.2 ile düzeldi; script'ler artık dizini elle doldurmadan geçiyor.
- [x] `scripts/test-subscription.sh`: iptalden sonra `/api/subscriptions/me` ve faturalar 404 dönüyor, script yarıda kalıyordu. 4.8 ile düzeldi.
- [x] `scripts/test-api.sh`: hız limitini `/health` ile deniyordu, oysa `/health` limite girmez. Artık `/api/plans` kullanıyor.

Denemede bulunan ve düzeltilen:

- `user-service` ve `subscription-service` her `/health/ready` isteğinde yeni bir RabbitMQ bağlantısı açıp bırakıyordu. Yaklaşık 1.100 bağlantıda broker bellek alarmı verdi ve bütün yayıncıları durdurdu; event'ler kayboldu. Health check artık singleton. Onay beklemeyen outbox'ın bunu gizlemesi 5.2'nin konusu.

Denemede bulunan ve açık kalan:

- [x] `web/src/components/admin/admin-guard.tsx`: admin sayfası yenilenince ya da adresi doğrudan açılınca `/browse`'a atıyordu, çünkü kontrol oturum bilgisi tarayıcıdan okunmadan çalışıyordu. D aşamasında düzeldi.
- [x] Plan özellikleri abonelik sayfasında ham JSON olarak görünüyordu (`["Ad-supported"`). Event aşamasında düzeldi.

Bilinen sınırlar:

- Süreç ücret ile kayıt arasında ölürse ücret iadesiz kalır (ödeme sahte, K10).
- Kayıtlı olmayan e-posta ile giriş daha hızlı 401 alır, çünkü BCrypt çalışmaz.
- Son profil de silinebilir.
- HTTPS'siz ve localhost dışı bir adreste tarayıcı Web Locks sunmaz. İki sekme aynı anda token yenilerse oturum kapanabilir.
- `X-Session-Id` header'ını istemci seçtiği için eşzamanlı izleme limiti aşılabilir (aşağıdaki "almadıklarım" listesinde).
- `next` 16.1.6 için kritik npm uyarısı var; 5.13'te yükselt.
- Eski seed şifresi git geçmişinde ve `docs/` altında duruyor, artık kullanma.
- Aboneliği olmayan kullanıcı plan kartında "Plan Seç" yerine "Yükselt" görüyor (`web/src/components/subscription/plan-cards.tsx`).

### 3.1 Gateway: sahte header temizliği, method'a duyarlı public route, Admin kontrolü

**Boyut:** S · **Dal:** `fix/gateway/public-route-auth` · **Bağımlılık:** yok

**Sorun:** `/api/catalog/` her method için public (`gateway/internal/middleware/auth.go:12-19`), bu yüzden token olmadan film eklenebiliyor. Public route'larda istemcinin gönderdiği `X-User-*` header'ları aynen iletiliyor (`auth.go:33-36`).

**Yapılacaklar**
- [x] `gateway/internal/middleware/auth.go:32`: ilk iş olarak her istekte `X-User-Id` ve `X-User-Role` sil.
- [x] `auth.go:61-72`: `isPublicRoute` method da alsın. `/api/catalog/`, `/api/plans` (ve `/api/plans/`) ile `/api/search/trending` yalnızca GET/HEAD ile public. `/api/auth/`, `/health`, `/ws/`, `/metrics` aynı kalır.
- [x] `gateway/internal/middleware/streaming_auth.go:17-30`: `/api/catalog` altında GET/HEAD/OPTIONS dışındaki method'lar `Admin` istesin. `requiresAdmin` de method alır.

**Test:** İmza değiştiği için mevcut `TestIsPublicRoute` (`gateway/internal/middleware/auth_test.go`) ve `TestRequiresAdmin` (`gateway/internal/middleware/streaming_auth_test.go`) güncellenir. Yeni: `Auth_PostCatalogWithoutToken_Returns401`, `Auth_PublicRouteWithForgedRoleHeader_StripsHeader`, `StreamingAuth_PostCatalogAsUser_Returns403`.

**Kabul:** Token'sız `POST /api/catalog/movies` 401, normal kullanıcı 403, admin 201 alır. Katalog GET'leri token'sız çalışır.

### 3.2 catalog-service: admin endpoint'lerinde rol kontrolü

**Boyut:** S · **Dal:** `fix/catalog-service/admin-role-check` · **Bağımlılık:** 3.1

**Sorun:** Üç yazma endpoint'i rol bakmıyor (`services/catalog-service/src/CatalogService.Api/Controllers/MoviesController.cs:80`, `services/catalog-service/src/CatalogService.Api/Controllers/SeriesController.cs:86` ve `:104`). Kural 8.2 admin endpoint'lerinde rol kontrolü istiyor.

**Yapılacaklar**
- [x] `services/catalog-service/src/CatalogService.Api/Filters/AdminOnlyAttribute.cs` (yeni): `X-User-Role` değeri `Admin` değilse 403 döndür. JWT doğrulaması eklenmez.
- [x] Attribute'u üç POST action'a koy.
- [x] `scripts/seed-catalog.sh` zaten admin token gönderiyor (satır 42, 60). Gateway üzerinden çalışmaya devam eder, değişiklik gerekmez. `scripts/test-search.sh:402` de token gönderiyor.

**Test:** `services/catalog-service/tests/CatalogService.UnitTests/Controllers/AdminOnlyAttributeTests.cs` (yeni): `OnAuthorization_WithoutAdminRole_ReturnsForbidden`, `OnAuthorization_WithAdminRole_Passes`.

**Kabul:** `:5002`'ye header'sız POST 403 alır. `scripts/seed-catalog.sh` 201 basar.

### 3.3 user-service: sahiplik kontrolü ve profil PUT/DELETE

**Boyut:** M · **Dal:** `fix/user-service/profile-ownership` · **Bağımlılık:** yok

**Sorun:** Kullanıcı ID'si istekten alınıyor, token'la karşılaştırılmıyor (`services/user-service/src/UserService.Api/Controllers/ProfileController.cs:26-55`, `services/user-service/src/UserService.Api/Controllers/WatchlistController.cs:31-71`). Web `PUT` ve `DELETE /api/profile/{id}` çağırıyor (`web/src/lib/api/auth.ts:53-63`) ama bu endpoint'ler yok.

**Yapılacaklar**
- [x] `UserService.Api`: `NameIdentifier` claim'ini okuyan tek bir extension ekle (yeni). Örnek okuma: `services/user-service/src/UserService.Api/Controllers/UsersController.cs:32-36`.
- [x] `ProfileController`: `GET user/{userId}` claim'den farklı ID için 404 dönsün. `POST` kullanıcıyı claim'den alsın, body'deki `userId` yok sayılsın (web göndermeye devam edebilir).
- [x] `GetWatchlist`, `AddToWatchlist` ve silme komutlarına `UserId` ekle. Handler profilin bu kullanıcıya ait olduğunu doğrulasın (`services/user-service/src/UserService.Application/Commands/AddToWatchlist/AddToWatchlistHandler.cs:23-27` yalnızca varlığa bakıyor). Değilse `ProfileNotFoundException` (yeni) fırlatsın ve `services/user-service/src/UserService.Api/Middleware/ExceptionHandlingMiddleware.cs:33-42` bunu 404'e eşlesin. Bugünkü `InvalidOperationException` 400 döner.
- [x] `WatchlistController.cs:62-71`: repository çağrısı yerine `RemoveFromWatchlist` komutu (yeni). Controller'daki `IWatchlistRepository` bağımlılığını kaldır.
- [x] `PUT /api/profile/{id}`: body `{ "name", "icon", "isKids" }`, 200 ve `ProfileDto` döner. `icon` küçük harfli string (`"smile"`). `DELETE /api/profile/{id}`: 204. Başkasının profili 404.
- [x] `UpdateProfile` ve `DeleteProfile` komutları, handler'lar, `UpdateProfileValidator` (yeni) ve `IProfileRepository` metotları. Command controller'da kurulduğu için `ValidationFilter` onu görmez; 3.7'ye kadar handler `ValidateAndThrowAsync` çağırsın. Watchlist satırları cascade ile silinir (`services/user-service/src/UserService.Infrastructure/Persistence/Configurations/ProfileConfiguration.cs:46-50`).

**Test:** Bu görevde handler birim testleri (`services/user-service/tests/UserService.UnitTests/Commands/`): `UpdateProfile_OfAnotherUser_ThrowsProfileNotFound`, `DeleteProfile_OfAnotherUser_ThrowsProfileNotFound`, `RemoveFromWatchlist_OfAnotherUser_ThrowsProfileNotFound`. HTTP testleri 2.1'de yazılır: `GetUserProfiles_ForAnotherUser_ReturnsNotFound`, `UpdateProfile_WithOwnProfile_ReturnsOk`, `DeleteProfile_OfAnotherUser_ReturnsNotFound`, `RemoveFromWatchlist_OfAnotherUser_ReturnsNotFound`.

**Kabul:** İkinci kullanıcının token'ıyla birinci kullanıcının profil ve listesine erişilemez. Web'de profil düzenleme ve silme çalışır (aktif profil temizliği 2.10'da).

### 3.4 Auth: 401 kodları, refresh token hash, logout

**Boyut:** M · **Dal:** `fix/user-service/auth-token-hygiene` · **Bağımlılık:** 2.5. API ve web aynı PR'da birleşmeli. 2.5 olmadan aşağıdaki migration kullanıcıları `/login` ve `/browse` döngüsüne sokar.

**Sorun:** Yanlış şifre 404, geçersiz refresh token 400 dönüyor (`services/user-service/src/UserService.Application/Commands/LoginUser/LoginUserHandler.cs:30,36`, `services/user-service/src/UserService.Application/Commands/RefreshToken/RefreshTokenHandler.cs:25`, `services/user-service/src/UserService.Api/Middleware/ExceptionHandlingMiddleware.cs:33-42`). Refresh token düz metin saklanıyor (`services/user-service/src/UserService.Infrastructure/Services/JwtTokenService.cs:63-85`) ve logout endpoint'i yok.

**Yapılacaklar**
- [x] `InvalidCredentialsException` (yeni) ekle, 401'e eşle. Login handler'ı ve refresh handler'ın iki hata yolu bunu fırlatsın.
- [x] `services/user-service/src/UserService.Infrastructure/Services/JwtTokenService.cs`: kaydederken (satır 75) ve ararken (satır 101) token'ın SHA-256 hash'ini kullan. İstemciye ham değer gider.
- [x] Migration `HashRefreshTokens` (yeni): `DELETE FROM refresh_tokens;`. Düz metin kayıtlar silinir, herkes bir kez yeniden giriş yapar. `Down` veri geri getirmez.
- [x] `AuthController`: `POST /api/auth/logout`, body `{ "refreshToken" }`, token'ı revoke eder, her durumda 204. Handler mevcut `ConsumeRefreshTokenAsync`'i çağırabilir.
- [x] `web/src/lib/api/client.ts:70-76`: `/api/auth/` isteklerinde 401 için refresh deneme (2.5 eklediyse yalnızca doğrula). Yoksa yanlış şifrede sayfa `/login`'e yeniden yüklenir ve hata mesajı kaybolur.
- [x] `web/src/lib/api/auth.ts`: `logout(refreshToken)` fonksiyonu ekle.
- [x] `web/src/lib/hooks/use-auth.ts:34-38`: logout önce API'yi çağırsın (hata olsa da yerel temizlik yapılsın). `web/src/components/layout/profile-switcher.tsx:95` de bu hook'u kullansın.

**Test:** `services/user-service/tests/UserService.UnitTests/Commands/LoginUserHandlerTests.cs:89-126` beklenen exception'ı güncelle. `services/user-service/tests/UserService.UnitTests/Services/JwtTokenServiceTests.cs:129` ve `:183` ham token ile arıyor; hash ile arasın. Yeni: `GenerateRefreshTokenAsync_StoresHashOnly`. HTTP testleri 2.1'de yazılır: `Login_WithInvalidPassword_ReturnsUnauthorized`, `Refresh_AfterLogout_ReturnsUnauthorized`.

**Kabul:** Yanlış şifre 401 döner ve web formda hata gösterir. Logout sonrası eski refresh token 401 alır. Tabloda ham token yoktur.

### 3.5 Seed kullanıcıları flag arkasında, şifre config'den

**Boyut:** S · **Dal:** `fix/user-service/seed-admin-flag` · **Bağımlılık:** 1.1, 1.5 (compose map biçimi ve typed options kalıbı)

**Sorun:** Kaynak kodda şifresi yazılı bir admin her ortamda oluşturuluyor (`services/user-service/src/UserService.Infrastructure/Persistence/DbSeeder.cs:15-22`, `services/user-service/src/UserService.Api/Program.cs:181-199`).

**Yapılacaklar**
- [x] `Seed:DemoUsers` (varsayılan `false`, `services/user-service/src/UserService.Api/appsettings.json`) ve `Seed:DemoPassword` için typed options (K3). Flag açıkken şifre zorunlu ve Kural 8.3'e uygun. `DbSeeder` şifreyi buradan alsın; flag kapalıysa hiçbir şey eklemeden dönsün.
- [x] `docker-compose.override.yml`: `Seed__DemoUsers: "true"`, `Seed__DemoPassword: ${SEED_DEMO_PASSWORD:?SEED_DEMO_PASSWORD gerekli}`. `.env.example`'a boş `SEED_DEMO_PASSWORD=` ve kural notu ekle.
- [x] Seed hesabıyla giriş yapan script'lerden şifreyi kaldır, `SEED_DEMO_PASSWORD` env'den (yoksa `.env`'den) okunsun: `scripts/seed-catalog.sh:9`, `scripts/upload-test-video.sh:15`, `scripts/generate-interactions.sh:18`, `scripts/test-streaming.sh:13`, `scripts/test-search.sh:13`.
- [x] `scripts/test-e2e.sh:13` ve `scripts/test-subscription.sh:13` yalnızca yeni hesap açıyor. Kendi test şifrelerini kullanabilirler.
- [x] `scripts/run-local.sh` (1.9) user-service'e `Seed__*` değerlerini versin, README'ye yaz.
- [x] Yerel `.env`'e `SEED_DEMO_PASSWORD` ekle: en az 8 karakter, büyük harf, küçük harf ve rakam. `$`, `"` ve `\` kullanma. Boşsa compose başlamaz.
- [x] Mevcut volume'daki kullanıcılar eski şifreyle kalır. Değiştirmek için seed kullanıcılarını silip servisi yeniden başlat. Bu Mac'te gerekmedi: beş seed hesabı da `.env`'deki şifreyle giriş yapıyor.

**Test:** `services/user-service/tests/UserService.UnitTests/Persistence/DbSeederTests.cs` (yeni): `SeedAsync_WithConfiguredPassword_HashesThatPassword`, `SeedAsync_WhenDisabled_CreatesNoUsers`. Integration test bunu göremez, `Testing` ortamında seeder hiç çağrılmıyor (`services/user-service/src/UserService.Api/Program.cs:181`).

**Kabul:** Override'sız temiz kurulumda seed kullanıcısı oluşmaz. Kaynak kodda ve script'lerde seed hesaplarının şifresi kalmaz.

### 3.6 Kart numarasını saga state'ten çıkar

**Boyut:** S · **Dal:** `fix/subscription-service/remove-card-number` · **Bağımlılık:** yok

**Sorun:** Tam kart numarası `saga_states.state_data` içine yazılıyor (`services/subscription-service/src/SubscriptionService.Application/Sagas/SagaStateData.cs:7,20`, `services/subscription-service/src/SubscriptionService.Application/Sagas/SubscriptionSaga.cs:64`, `services/subscription-service/src/SubscriptionService.Application/Sagas/ChangePlanSaga.cs:69`).

**Yapılacaklar**
- [x] İki `CardNumber` property'sini `CardLastFour` yap. Saga başında güvenli hesapla (4 karakterden kısa girdi patlamasın). Tam numara yalnızca `ChargeAsync`'e argüman olarak gitsin (`SubscriptionSaga.cs:84`, `ChangePlanSaga.cs:98`). `Payment` satırları `sagaData.CardLastFour` kullansın (`SubscriptionSaga.cs:213,262`, `ChangePlanSaga.cs:193,234,251`).
- [x] Migration `ScrubCardNumberFromSagaStates` (yeni). `Down` boş kalır, silinen veri dönmez.

```sql
UPDATE saga_states
SET state_data = (state_data::jsonb - 'CardNumber')::text
WHERE state_data LIKE '%"CardNumber"%';
```

**Test:** `services/subscription-service/tests/SubscriptionService.UnitTests/Sagas/SubscriptionSagaTests.cs`, `services/subscription-service/tests/SubscriptionService.UnitTests/Sagas/ChangePlanSagaTests.cs`: `ExecuteAsync_AnyOutcome_DoesNotPersistCardNumber`.

**Kabul:** Migration sonrası `state_data` içinde `CardNumber` geçen satır yoktur.

### 3.7 Validator'ları MediatR pipeline'ında çalıştır

**Boyut:** M · **Dal:** `fix/platform/command-validation` (istenirse servis başına PR) · **Bağımlılık:** yok

**Sorun:** `ValidationFilter` yalnızca action argüman tipine bakıyor (`services/user-service/src/UserService.Api/Filters/ValidationFilter.cs:16-36` ve subscription'daki eşi). user ve subscription'da controller içinde kurulan `RateContentCommand`, `CreateSubscriptionCommand`, `ChangePlanCommand` hiç validate edilmiyor.

**Yapılacaklar**
- [x] user, subscription ve catalog servislerinin `Application` projesine ayrı ayrı `ValidationBehavior<TRequest,TResponse>` (yeni) ekle (Kural 2.1). `AddMediatR` içinde `cfg.AddOpenBehavior(typeof(ValidationBehavior<,>))` (`src/*.Api/Program.cs`: user `:115-116`, subscription `:81-82`, catalog `:75-76`).
- [x] Eksik validator'lar (yeni): `CreateProfile`, `AddToWatchlist` (`ContentId` en fazla 256), `CreateSeries`, `AddEpisode`. `scripts/seed-catalog.sh` verisi bunlardan geçmeli. 3.3'te handler'a konan validator çağrısını sil.
- [x] Pipeline, `EncodingResultConsumer`'ın gönderdiği `UpdateVideoStatusCommand`'ı da validate etmeye başlar. Geçerli mesajlar geçer. Consumer `ValidationException`'ı yakalar ve mesajı DLQ'ya gönderir; yoksa boş `ContentId` kuyrukta sonsuza kadar dönerdi.
- [x] Kart validator'larına `Length(13, 23)` ekle (`services/subscription-service/src/SubscriptionService.Application/Commands/CreateSubscription/CreateSubscriptionValidator.cs`, `services/subscription-service/src/SubscriptionService.Application/Commands/ChangePlan/ChangePlanValidator.cs`).
- [x] Sayfalama: query validator'larıyla `page` 1-1.000.000 (daha büyüğü `int` taşmasıyla 500 veriyordu), `pageSize` 1-100 (Kural 5.5). Payment geçmişinde `limit` 1-100, `offset >= 0`. `services/catalog-service/src/CatalogService.Api/Controllers/SeriesController.cs:42` repository'yi doğrudan çağırdığı için orada `Math.Clamp` kullan.
- [x] Üç servisin exception middleware'i `ValidationException`'ı zaten 400'e çeviriyor, ek iş yok.

**Test:** `Handle_WithInvalidCommand_ThrowsValidationException` (behavior), `RateContent_WithRatingOutOfRange_ReturnsBadRequest`, `CreateSubscription_WithShortCardNumber_ReturnsBadRequest`.

**Kabul:** Rating 999 ve boş kart 400 döner, DB'de satır oluşmaz. `page=0` 500 vermez.

### 3.8 Çift abonelik, çift ücret ve iptal edilen istek

**Boyut:** L · **Dal:** `fix/subscription-service/duplicate-charge` · **Bağımlılık:** 3.6

**Sorun:** İki eşzamanlı istek de ücret çekebiliyor. `TransactionId` geç atandığı için (`services/subscription-service/src/SubscriptionService.Application/Sagas/SubscriptionSaga.cs:249-266`) kaybeden istek iade almıyor. Ücret ve telafi istek token'ıyla çalışıyor (`:83-87`, `:130-131`).

**Yapılacaklar**
- [x] `services/subscription-service/src/SubscriptionService.Infrastructure/Persistence/Configurations/SubscriptionConfiguration.cs`: filtered unique index. Migration (yeni) ve snapshot güncellenir.

```csharp
builder.HasIndex(s => s.UserId, "idx_subscriptions_user_id_open")
    .IsUnique()
    .HasFilter("status IN ('Active','PendingPayment')");
```

- [x] Migration index'ten önce veriyi temizlesin: tüm `PendingPayment` satırları `Failed`, aynı kullanıcının fazla `Active` satırları (en yenisi hariç) `Cancelled`.
- [x] `services/subscription-service/src/SubscriptionService.Infrastructure/Persistence/SubscriptionUnitOfWork.cs:14-17`: bu index'in `23505` hatasını `ActiveSubscriptionExistsException`'a çevir (`userId`, `DbUpdateException.Entries` içindeki `Subscription`'dan alınır). `SubscriptionSaga.cs:116`: `catch (ActiveSubscriptionExistsException) when (!pendingPhaseCommitted) { throw; }` ekle (409 dönsün, 422 değil).
- [x] `ValidatePlanAsync` (`:139-156`): 5 dakikadan eski `PendingPayment` kaydını `Failed` yap (`ISubscriptionRepository`'ye yeni sorgu; `GetActiveByUserIdAsync` yalnızca `Active` döner). Yoksa yarıda kalan süreç kullanıcıyı kilitler.
- [x] İki saga'da `ChargeAsync` ve sonrası (kayıt, telafi) `CancellationToken.None` kullansın. `sagaData.TransactionId` ücretten hemen sonra atansın (`SubscriptionSaga.cs:87`, `services/subscription-service/src/SubscriptionService.Application/Sagas/ChangePlanSaga.cs:101` civarı).
- [x] Idempotency (plan yükseltmede index korumaz): isteğe bağlı `Idempotency-Key` header'ı, `saga_states.idempotency_key` (yeni kolon, `userId:key`, unique, NULL hariç). Tekrar gelen anahtar ücretten önce 409 alır. Header `services/subscription-service/src/SubscriptionService.Api/Controllers/SubscriptionsController.cs:28-70`'te okunur, command ile saga'ya taşınır. Unique ihlali UnitOfWork'te yeni bir conflict exception'a çevrilir ve iki saga'nın genel `catch`'ine takılmadan 409 döner.
- [x] `gateway/internal/middleware/cors.go:32-38`: `Idempotency-Key`'i izinli header'lara ekle. Web'den (`web/src/lib/api/subscription.ts:19-42`) önce veya aynı PR'da birleşmeli.
- [x] Web, form açılınca bir anahtar üretir ve yalnızca 422'den sonra yeniler. Zaman aşımı, 409, 429 ve 5xx'ten sonra ücret alınmış olabilir, bu yüzden aynı anahtar gider ve abonelik yeniden sorgulanır.
- [x] Web kart numarasını Luhn ile de kontrol eder; API artık `1234567890123456` gibi numaraları reddediyor.

**Test:** Mevcut `services/subscription-service/tests/SubscriptionService.UnitTests/Sagas/SubscriptionSagaTests.cs` ve `services/subscription-service/tests/SubscriptionService.UnitTests/Sagas/ChangePlanSagaTests.cs` yeni parametreye göre güncellenir. Yeni: `ExecuteAsync_DuplicatePendingInsert_ThrowsConflictWithoutCharge`, `ExecuteAsync_RequestCancelledAfterCharge_CompletesOrRefunds`, `ExecuteAsync_FailureAfterCharge_RefundsTransaction`, `ChangePlan_WithRepeatedIdempotencyKey_ChargesOnce`. InMemory provider unique index uygulamaz. Index'i elle iki paralel `curl` ile doğrula.

**Kabul:** Paralel iki abone olma isteğinden biri 201, diğeri 409 alır ve tek payment satırı oluşur.

### 3.9 Rate limit: X-Forwarded-For'a güvenme, auth route'larına sıkı limit

**Boyut:** S · **Dal:** `fix/gateway/auth-rate-limit` · **Bağımlılık:** yok

**Sorun:** İstemci IP'si istemcinin yazdığı header'dan okunuyor (`gateway/internal/middleware/ratelimit.go:129-145`). Her istekte farklı değer yeni bir bucket açıyor.

**Yapılacaklar**
- [x] `extractClientIP` yalnızca `RemoteAddr` kullansın. Önde güvenilen proxy yok. Gelen `X-Forwarded-For` ve `X-Real-IP` header'larını sil.
- [x] `/api/auth/` altındaki her POST için ikinci bucket (`ratelimit:auth:<ip>`), `logout` hariç. Üç yolu tek tek saymak yetmez: ASP.NET `/api/auth/Login` adresini de kabul eder.
- [x] Yolunda `.` veya `..` parçası olan istek 400 alır (`gateway/internal/middleware/path.go`). `/api/users/%2e%2e/auth/login` gateway'e `/api/users` görünüyor, user-service'te girişi çalıştırıyordu; limit böyle aşılıyordu. `NewRateLimiter` imzasını bozmadan ayrı bir setter ile ver (`gateway/cmd/gateway/main.go:109-113`).
- [x] `gateway/config.yaml:10-13` ve `gateway/internal/config/config.go:44-49`: `auth_requests_per_second: 0.2`, `auth_burst: 10`. `SetDefault` ekleme (K2); 1.2 henüz girmediyse geçici olarak eklenir.
- [x] Docker altında istemciler aynı IP görünebilir. Test script'leri art arda koşunca 429 alırsa burst'ü artır.

**Test:** `gateway/internal/middleware/ratelimit_test.go`: eski `TestExtractClientIP_XForwardedFor`, `TestExtractClientIP_XRealIP` ve `TestSplitFirst` silinir (`splitFirst` de gider). Yeni: `Middleware_WithRotatingForwardedFor_StillLimits`, `Middleware_LoginOverBurst_Returns429`.

**Kabul:** Header değiştirerek yapılan 11. hızlı login denemesi 429 alır. Diğer route'ların limiti değişmez.

### 3.10 streaming-service: istenen kalitede tier kontrolü

**Boyut:** S · **Dal:** `fix/streaming-service/quality-tier` · **Bağımlılık:** yok

**Sorun:** Tier filtresi yalnızca master playlist'te var (`services/streaming-service/internal/handler/manifest.go:106-111`). Basic kullanıcı `4k/playlist.m3u8` ve segment'leri doğrudan alabiliyor (`manifest.go:90`, `services/streaming-service/internal/handler/segment.go:29`).

**Yapılacaklar**
- [x] `services/streaming-service/internal/hls/quality.go`: `IsAllowed(tier, label)` (yeni). Bilinmeyen etiket reddedilir.
- [x] `services/streaming-service/internal/middleware/subscription.go:9-30`: `r.PathValue("quality")` doluysa kontrol et, izin yoksa 403. `services/streaming-service/cmd/streaming/main.go:264-274` zaten üç route'u bu middleware'den geçiriyor.

**Test:** `services/streaming-service/internal/middleware/subscription_test.go`: `Subscription_BasicUserRequests4k_Returns403`, `Subscription_PremiumUserRequests4k_Passes`.

**Kabul:** Basic token ile `/stream/{id}/4k/playlist.m3u8` 403, `720p` 200 döner.

### 3.11 Gateway: CORS origin listesi

**Boyut:** S · **Dal:** `fix/gateway/cors-origins` · **Bağımlılık:** 1.2

**Sorun:** Gateway her origin'e izin veriyor (`gateway/internal/middleware/cors.go:23`). Kural 8.2 yalnızca bilinen origin'leri istiyor.

**Yapılacaklar**
- [x] `gateway/config.yaml`: `cors.allowed_origins: ["http://localhost:3001"]`. `gateway/internal/config/config.go`: `CORSConfig`; `validate` boş listeyi ve `*` değerini reddetsin.
- [x] `cors.go:21`: `DefaultCORSOptions(allowedOrigins []string)`. Çağıran: `gateway/cmd/gateway/main.go:131`.
- [x] Başka origin gerekirse `GATEWAY_CORS_ALLOWED_ORIGINS=http://a,http://b`. Viper virgülle ayrılmış değeri listeye çevirir. `docker-compose.yml` değişkeni gateway'e geçirir; boşsa `config.yaml` geçerlidir.

**Test:** `gateway/internal/middleware/cors_test.go:11,30,101,126,152` yeni imzaya uyar. Yeni: `CORS_UnknownOrigin_OmitsAllowOriginHeader`, `Load_WithWildcardOrigin_ReturnsError`.

**Kabul:** Web `:3001`'den çalışır. Başka bir origin'den gelen istekte `Access-Control-Allow-Origin` dönmez.

### Bu pakete almadıklarım
- Refresh token reuse detection: iki sekmenin eşzamanlı refresh'i oturumu düşürür.
- Süresi dolmuş token temizliği, email normalizasyonu: düşük değer.
- Yarım kalan saga'lar için recovery worker: ödeme sahte (K10).
- Farklı anahtarlı eşzamanlı plan değişikliği (iki sekme): nadir.
- Sunucu tarafı playback session ID (eşzamanlı izleme limiti aşılabiliyor): ayrı tasarım ister.
- Servislerde JWT doğrulama: Kural 8.2 istemiyor (K8).
- HttpOnly cookie ve WebSocket ticket: auth akışını değiştirir.
- Kural 5.4 hata formatı: hiçbir servis uymuyor, ayrı iş.

---

## 4. Event sözleşmesi ve video durumu

Bugün hiçbir catalog event'i tüketilemiyor: payload iki kez JSON'a çevriliyor. Ayrıca encode sonucu catalog'a hiç yazılmıyor.

**Durum (30 Aralık 2026):** 4.1 - 4.3 ve 4.5 - 4.11'in kodu `fix/platform/events` dalında (4.4 daha önce bitmişti). Birim testleri geçti: user 79, catalog 110, subscription 115, encoding 47, web ve dört Go servisi. Docker'da ayrı ve boş bir compose projesinde denendi. Eski makinedeki volume'lar bu sürümle açılmadı ve açılmayacak: proje Mac'e geçiyor, orada boş veriyle başlanıyor ([mac-setup.md](../mac-setup.md)).

Docker'da denenenler:

- [x] `test-e2e.sh` 40/40, `test-subscription.sh` 46/46, `test-search.sh` 32/32, `test-api.sh` 15/15, `upload-test-video.sh` 20/20, `test-streaming.sh` 23/23. Arama dizini elle doldurulmadı, event'ler doldurdu.
- [x] Yeni film, dizi ve bölüm aramaya ve `content_features`'a düşüyor. Normal akış `streamvault.dead-letters`'a mesaj bırakmıyor, `contentId`'si boş mesaj bir kez düşüyor (4.1, 4.2).
- [x] Biten video `complete`, `100` olarak yazılıyor, izlenme sayısı artıyor, puan kaydediliyor (4.5).
- [x] Abonelik, plan değişikliği, iptal, dönem sonu, yeniden abonelik. Aynı anda iki iptal 200 ve 409. İptalden sonra tier dönem sonuna kadar kalıyor, sonra `Free` oluyor. Eski düz mesajlar da okunuyor (4.6 - 4.8).
- [x] İki migration, eski biçimde hazırlanmış satırlarla gerçek Postgres'te: yalnız beklenen satırlar değişti (4.5, 4.8).
- [x] Yükleyen admin "Video Hazır" bildirimini sayfada görüyor, maili kayıtlı adresine geliyor (4.9 - 4.11).
- [x] `user-service` kapalıyken abonelik 201, uygulama içi bildirim geliyor, mail kanalı `failed`. Log'larda e-posta adresi yok (4.11).
- [x] `scripts/republish-catalog.sh` 46 içeriğin hepsini hatasız yayınladı (4.3).

Denemede bulunan ve düzeltilen:

- Arama servisi boş sonuçları da 5 dakika saklıyordu. Dizine düşmeden önce aranan film bu süre boyunca bulunamıyordu. Boş sonuç artık saklanmıyor.
- `scripts/test-e2e.sh` film adını 20 karakterde kesip arıyordu, kelime ortadan bölününce sonuç çıkmıyordu.

Yeni makinede ilk açılıştan sonra bir kez yapılacak:

- [x] `scripts/seed-search-index.sh` ve `scripts/republish-catalog.sh` (4.3). Mac'te 30 Aralık 2026'da çalıştırıldı: 30 içerik arama dizininde ve öneri veritabanında, DLQ boş.

Bilinen sınırlar:

- Migration'ın yeniden `Active` yaptığı aboneliklerin kullanıcı tier'ı `Free` kalır, elle düzeltilir (4.8).
- İptal, süre bitimi ve plan değişikliği için mail şablonu yok; bu olaylarda yalnız uygulama içi bildirim gider.
- Adres sorgusu başarısız olursa mail yeniden denenmez.
- Mail konusundaki Türkçe karakterler MIME ile kodlanmıyor.
- `CatalogSeeder.cs`'in ilk açılışta yazdığı 30 örnek içerik event üretmez. Aramaya ve öneriye `seed-search-index.sh` ve `republish-catalog.sh` ile girer (README'de yazıyor).
- Dolu arama sonuçları 5 dakika saklanır; aynı arama kısa süre önce yapıldıysa yeni içerik o listede geç görünür.

**Kurallar**
- Routing key, exchange ve queue adları değişmez. Yalnız body içindeki `eventType` Kural 3.3'e uyar. Outbox'taki `EventType` kolonu routing key olarak kullanılıyor, ona dokunma.
- Envelope (Kural 3.4): `eventId`, `eventType`, `timestamp`, `source`, `correlationId`, `data`.
- Sıra: önce consumer, sonra producer. 4.1 → 4.2 → 4.3; 4.6 → 4.7 → 4.8; 4.4 → 4.9 → 4.10. 4.5 yalnız 4.1'i bekler.

| Exchange / routing key | `eventType` şimdi → sonra | Producer | Consumer | Değişiklik |
|---|---|---|---|---|
| `catalog.events` / `content.created` | `content.created` → `catalog.content.created` | `services/catalog-service/src/CatalogService.Application/Commands/CreateMovie/CreateMovieHandler.cs`, `services/catalog-service/src/CatalogService.Application/Commands/CreateSeries/CreateSeriesHandler.cs` | search, recommendation, notification | 4.1, 4.2 |
| `catalog.events` / `content.updated` | `content.updated` → `catalog.content.updated` | `services/catalog-service/src/CatalogService.Application/Commands/AddEpisode/AddEpisodeHandler.cs`, `services/catalog-service/src/CatalogService.Application/Commands/UpdateVideoStatus/UpdateVideoStatusHandler.cs` | search | 4.1, 4.2 |
| `catalog.events` / `content.deleted` | yok (yayınlayan yok) | yok | search | Binding kalır |
| `watch.events` / `watch.completed` | `watch.completed` → `streaming.watch.completed` | `services/streaming-service/internal/progress/watch_publisher.go` | recommendation, search | 4.5 |
| `user.events` / `content.rated` | `content.rated` → `user.content.rated` | `services/user-service/src/UserService.Application/Commands/RateContent/RateContentHandler.cs` | recommendation | 4.5 |
| `subscription.events` / `subscription.created` | envelope yok → `subscription.subscription.created` | `services/subscription-service/src/SubscriptionService.Application/Sagas/SubscriptionSaga.cs` | user, notification | 4.6, 4.7 |
| `subscription.events` / `subscription.cancelled` | envelope yok → `subscription.subscription.cancelled` | `services/subscription-service/src/SubscriptionService.Application/Commands/CancelSubscription/CancelSubscriptionHandler.cs` | user, notification | 4.6 - 4.8 |
| `subscription.events` / `plan.changed` | envelope yok → `subscription.plan.changed` | `services/subscription-service/src/SubscriptionService.Application/Sagas/ChangePlanSaga.cs` | user, notification | 4.6, 4.7 |
| `subscription.events` / `subscription.expired` (yeni) | yok → `subscription.subscription.expired` | `services/subscription-service/src/SubscriptionService.Api/BackgroundServices/SubscriptionRenewalService.cs` | user, notification | 4.8 |
| `subscription.events` / `subscription.renewed` | `subscription.renewed` → `subscription.subscription.renewed` | `SubscriptionRenewalService.cs` | binding yok | 4.7; bilerek tüketicisiz |
| `subscription.events` / `subscription.payment.processed` | envelope yok → `subscription.payment.processed` | iki saga | binding yok | 4.7; bilerek tüketicisiz |
| `encoding` / `job.completed`, `job.failed` | `encoding.job.*` (değişmez, alanlar snake_case) | encoding `services/encoding-service/src/messaging/models.rs` | catalog, streaming, notification | 4.9, 4.10 |

`encoding` / `job.new` bir event değil, iş mesajıdır. Envelope eklenmez.

### 4.1 Catalog consumer'ları ve contract test altyapısı

**Boyut:** M · **Dal:** `fix/search-service/catalog-event-consumers` · **Bağımlılık:** yok

**Sorun:** Search `id` okuyor (`services/search-service/internal/model/event.go:21`, `:70`), catalog `contentId` gönderiyor. Recommendation da `id` okuyor (`services/recommendation-service/internal/model/event.go:17`). Search her upsert'te dokümanın tamamını yeniden yazıyor (`services/search-service/internal/consumer/catalog_consumer.go:162-181`), oysa `content.updated` kısmi veri taşıyor.

**Yapılacaklar**
- [x] `proto/events/catalog.content.created.json` ve `proto/events/catalog.content.updated.json` (yeni). `created` `data` alanları: `contentId, contentType, title, originalTitle, description, genres, tags, castNames, director, creator, releaseYear, maturityRating, thumbnailUrl, bannerUrl, durationSeconds`. `updated` `data` alanları: `contentId, contentType, updatedAt` ve isteğe bağlı `videoStatus, seasonCount, episodeCount, seasonNumber, episodeNumber, seriesId`.
- [x] Search ve recommendation `internal/model/event.go` dosyalarında JSON tag'i `id` → `contentId`. Boş `contentId` gelirse `Nack(false, false)`.
- [x] Search `catalog_consumer.go:151-159`: `created` ve `updated` ayrılır. `updated` için pointer alanlı `ContentUpdateData`; yalnız gelen alanlar ES partial update ile yazılır (upsert yok, 404 ise ack, trending meta'ya dokunma). `contentType == "episode"` ise yalnız ack; bölümün `videoStatus`'u dizi dokümanına yazılmaz.
- [x] Search `services/search-service/internal/elasticsearch/indexer.go`: `IndexDocument` yerine `_update` çağrısı: `upsert` tam doküman, `doc` ise `view_count` ve `video_status` olmadan (ikisinde `omitempty` yok, mevcut değeri ezer).
- [x] Aynı dosya `:197`: view count script'indeki `upsert`'ü kaldır (boş stub doküman üretiyor). Aynı PR'da 404'ü başarı say; yoksa `services/search-service/internal/consumer/watch_consumer.go:160-163` mesajı sonsuza kadar requeue eder.
- [x] `services/notification-service/internal/consumer/content_consumer.go:114`: beklenen değer `catalog.content.created`.
- [x] Her consumer kendi test helper'ını alır (Kural 2.1): çalışma klasöründen yukarı çıkıp `proto/events` klasörünü bulur.

```go
func sample(t *testing.T, name string) []byte {
	dir, _ := os.Getwd()
	for ; dir != filepath.Dir(dir); dir = filepath.Dir(dir) {
		if b, err := os.ReadFile(filepath.Join(dir, "proto", "events", name)); err == nil {
			return b
		}
	}
	t.Fatalf("sample %s not found", name)
	return nil
}
```

**Test:** `TestContentEventData_CatalogSample_DecodesAllFields` (search, recommendation, notification; her biri kendi `internal/model/event_test.go` (yeni) dosyasında). `TestContentUpdate_VideoStatusOnly_KeepsOtherFields` (search).

**Kabul:** Üç servis aynı örnek dosyayı okuyup dolu `contentId` üretir. Testler geçer.

### 4.2 Catalog producer: çift JSON, event adları, eksik alanlar

**Boyut:** M · **Dal:** `fix/catalog-service/event-payload` · **Bağımlılık:** 4.1

**Sorun:** `services/catalog-service/src/CatalogService.Infrastructure/Messaging/OutboxProcessor.cs:95-98` hazır JSON string'i veriyor, `services/catalog-service/src/CatalogService.Infrastructure/Messaging/RabbitMqPublisher.cs:45` onu tekrar serialize ediyor. Üç consumer da mesajı DLQ'ya atıyor.

**Yapılacaklar**
- [x] `services/catalog-service/src/CatalogService.Application/Events/IEventPublisher.cs:5`: `PublishAsync(string routingKey, string payload, ...)`. `RabbitMqPublisher.cs:45-46` yalnız `Encoding.UTF8.GetBytes(payload)` yapar.
- [x] Payload içindeki `eventType`: `services/catalog-service/src/CatalogService.Application/Commands/CreateMovie/CreateMovieHandler.cs:53`, `services/catalog-service/src/CatalogService.Application/Commands/CreateSeries/CreateSeriesHandler.cs:47`, `services/catalog-service/src/CatalogService.Application/Commands/AddEpisode/AddEpisodeHandler.cs:54`, `services/catalog-service/src/CatalogService.Application/Commands/UpdateVideoStatus/UpdateVideoStatusHandler.cs:73`, `:149` → `catalog.content.*`. `OutboxMessage.EventType` aynen kalır.
- [x] `CreateMovieHandler.cs:57-66` ve `CreateSeriesHandler.cs:51-59`: 4.1'deki alanları ekle. Movie için `durationSeconds = DurationMinutes * 60`. Series aynı anahtarları gönderir: `director = Creator`, `tags = []`, `durationSeconds = 0`. `maturityRating` `.ToString()` ile yazılır (enum, yoksa sayı gider ve Go tarafı parse edemez).
- [x] `AddEpisodeHandler.cs:58-65`: `seasonCount` ve `episodeCount` ekle.
- [x] `services/catalog-service/Dockerfile:29-32`: test stage'i `proto/`'yu görmüyor. `COPY --from=proto events /proto/events` ekle; komut `docker build --build-context proto=../../proto --target test .` olur. Aynı yerdeki `|| true` test hatalarını gizliyor, onu da sil.

**Test:** `services/catalog-service/tests/CatalogService.UnitTests/Messaging/CatalogEventContractTests.cs` (yeni): `CreateMovie_ValidCommand_PayloadMatchesSample`, `AddEpisode_ValidCommand_PayloadMatchesSample`. Mock `IOutboxRepository` ile payload yakalanır; alan adları ve JSON tipleri örnekle karşılaştırılır. Klasör `AppContext.BaseDirectory`'den yukarı çıkılarak bulunur. `OutboxProcessor_PendingMessage_PublishesPayloadUnchanged`.

**Kabul:** Yeni film aramada çıkar (`elasticsearch` profili açıkken). `streamvault.dead-letters` büyümez.

### 4.3 Eski içeriği yeniden indexle, DLQ'yu temizle

**Boyut:** S · **Dal:** `fix/catalog-service/reindex-content` · **Bağımlılık:** 4.2

**Sorun:** Bugüne kadarki catalog event'leri DLQ'da ve eski formatta. `scripts/seed-search-index.sh` yalnız Elasticsearch'ü doldurur, recommendation `content_features` boş kalır.

**Yapılacaklar**
- [x] Search için `scripts/seed-search-index.sh` çalıştır. Script `_bulk index` kullandığı için `view_count` sıfırlanır (`:36`, `:51`); bunu script başına yorum olarak yaz. Yorum yazıldı. Script bu Mac'te çalıştırılmadı, çünkü gerekmiyor (31 Aralık 2026): katalogdaki 45 içeriğin hepsi arama indeksinde ve `content_features` tablosunda var. Çalıştırmak yalnızca izlenme sayılarını sıfırlardı.
- [x] `seed-search-index.sh:56-57`: series API'si `totalSeasons`/`totalEpisodes` döner, `seasonCount`/`episodeCount` değil. Düzelt.
- [x] `scripts/republish-catalog.sh` (yeni): catalog API'den film ve dizileri sayfalayarak okur, `catalog.content.created` envelope'u üretir. RabbitMQ management API ile default exchange üzerinden yalnız `recommendation.catalog` queue'suna yayınlar (notification spam olmasın).
- [x] `streamvault.dead-letters`: `x-death` header'ından kaynağı kontrol et. Catalog kaynaklı mesajları replay etme, purge et. Başka kaynaklı mesaj varsa önce incele. Bu Mac'te kuyruk boş (31 Aralık 2026), silinecek mesaj yok.

**Test:** `sh scripts/republish-catalog.sh`, ardından her catalog içeriğinin `content_features` satırı olmalı.

**Kabul:** Eski içerik aramada ve öneride görünür. DLQ boştur.

### 4.4 Video durumu Ready/Error olabilsin

**Boyut:** M · **Dal:** `fix/catalog-service/video-status` · **Bağımlılık:** yok (backfill 4.2'den sonra çalıştırılır)

**Sorun:** `services/catalog-service/src/CatalogService.Application/Commands/UpdateVideoStatus/UpdateVideoStatusHandler.cs:176-191` `NotUploaded → Ready` geçişini reddediyor. Ara durumları yazan kimse yok. `services/catalog-service/src/CatalogService.Infrastructure/Messaging/EncodingResultConsumer.cs:178-183` reddedilen sonucu yine de ack'liyor. `services/catalog-service/tests/CatalogService.UnitTests/Commands/UpdateVideoStatusHandlerTests.cs` filmi hep `Encoding` durumunda kurduğu için hata görünmüyor.

**Karar:** Sonuç mesajları her durumdan `Ready` ve `Error`'a geçebilir. Ara durumları yayınlamak iki yeni producer ve queue'lar arası sıra sorunu getirir; gerekmiyor. Başarısız re-encode, eski dosyalar dursa da içeriği `Error` yapıyor ve `StreamingInfo`'yu siliyordu. Bu sınır 31 Aralık 2026'da kalktı: içerik `Ready` ise başarısız sonuç yok sayılır.

**Durum (29 Aralık 2026):** Düzeltildi ve Docker'da denendi: yüklenen video `Ready` oluyor, içeriği olmayan sonuç DLQ'ya düşüyor. Backfill script'i yazılmadı, çünkü bu makinede eski kayıt yok; eski veri taşınırsa gerekir.

**Yapılacaklar**
- [x] `IsValidTransition`: `(_, Ready) => true`, `(_, Error) => true`. Redelivery ve re-encode böylece idempotent olur. Diğer geçişler kalır.
- [x] `EncodingResultConsumer.cs:115`: `HandleMessageAsync` `Task<bool>` döner (`:178` sonucu veya bilinmeyen status `false`). `false` ise `:94`'teki ack yerine `BasicNack(requeue: false)`; mesaj DLQ'ya gider. Mevcut `EncodingResultConsumerTests` derlenmeye devam eder.
- [x] `services/catalog-service/tests/CatalogService.UnitTests/Commands/UpdateVideoStatusHandlerTests.cs:109-130` ve `:222-226`: `NotUploaded/Uploading/Queued → Ready` artık geçerli beklenir.
- [x] `scripts/backfill-video-status.sh` (yeni): Redis (db 0) `stream-info:*` değerlerini management API ile yalnız `encoding.results.catalog` queue'suna yayınlar. Reddedilen eski sonuçlar ack'lendiği için DLQ'da yoktur. Redis'ten silinmiş kayıtlar yeniden encode gerektirir. Script'i 5.5'ten önce çalıştır; o görev Redis verisini sıfırlar. Yazılmadı, gerekmedi (31 Aralık 2026): Redis'te kaydı olan 10 videonun 10'u da katalogda `Ready`.

**Test:** `Handle_NotUploadedToReady_SavesStreamingInfo`, `Handle_ReadyToReady_ReturnsTrue`, `HandleMessage_ContentNotFound_ReturnsFalse`.

**Kabul:** Yeni yüklenen video admin panelinde `Ready` olur. `/api/catalog/movies/{id}/streaming-info` kaliteleri döner.

### 4.5 İzleme yüzdesi ve watch/rating event adları

**Boyut:** S · **Dal:** `fix/recommendation-service/completion-field` · **Bağımlılık:** 4.1 (test helper)

**Sorun:** Streaming `completionPercentage` gönderiyor (`services/streaming-service/internal/messaging/publisher.go:41`), recommendation `completionPct` okuyor (`services/recommendation-service/internal/model/event.go:32`). Her bitirme %0 `view` olarak yazılıyor.

**Yapılacaklar**
- [x] `event.go:32` tag'i `completionPercentage` olur.
- [x] `services/streaming-service/internal/progress/watch_publisher.go:42` → `streaming.watch.completed`; `services/user-service/src/UserService.Application/Commands/RateContent/RateContentHandler.cs:43` → `user.content.rated`. Consumer'lar bu alana göre ayrım yapmıyor.
- [x] `proto/events/streaming.watch.completed.json`, `proto/events/user.content.rated.json` (yeni).
- [x] `services/recommendation-service/internal/repository/migrations/005_fix_watch_completion.sql` (yeni): eski satırlar düzeltilir. Streaming yalnız %90 ve üstünde yayınladığı için güvenlidir. `-- Up` / `-- Down` işaretleri zorunlu; `-- Up` yoksa servis açılmaz. Profiller sonraki etkileşimde veya batch'te yenilenir.

```sql
-- Up
UPDATE interactions SET interaction_type = 'complete', completion_pct = 100
WHERE interaction_type = 'view' AND completion_pct = 0 AND rating IS NULL;
-- Down
-- Geri alınamaz veri düzeltmesi.
```

**Test:** `TestWatchEventData_StreamingSample_ReadsPercentage`; `PublishWatchCompleted_ValidInput_MatchesSample` (`services/streaming-service/internal/progress/watch_publisher_test.go`, yeni), `RateContent_ValidRating_PayloadMatchesSample` (`services/user-service/tests/UserService.UnitTests/Commands/RateContentHandlerTests.cs`, yeni).

**Kabul:** Bir videoyu bitirince `interactions` tablosunda `complete`, `100` satırı oluşur.

### 4.6 Subscription consumer'ları envelope okusun

**Boyut:** S · **Dal:** `fix/user-service/subscription-envelope` · **Bağımlılık:** 4.1 (test helper)

**Sorun:** Subscription event'leri envelope'suz PascalCase record (`services/notification-service/internal/model/event.go:26-56`, `services/subscription-service/src/SubscriptionService.Application/Sagas/SubscriptionSaga.cs:305`). Kural 3.4'e uymuyor.

**Yapılacaklar**
- [x] `proto/events/subscription.{subscription.created,subscription.cancelled,plan.changed}.json` (yeni, `data` alanları camelCase).
- [x] `services/user-service/src/UserService.Infrastructure/Messaging/SubscriptionSyncConsumer.cs:126-159`: body'de `data` varsa onu, yoksa kökü deserialize et (case-insensitive zaten açık).
- [x] `services/notification-service/internal/consumer/subscription_consumer.go:118`, `:152`, `:178`: aynı ikili okuma. Go tag'leri camelCase olur; `encoding/json` eşleşmesi büyük/küçük harfe duyarsız olduğundan eski mesaj da okunur.

**Test:** `HandleMessage_EnvelopePayload_UpdatesTier`, `HandleMessage_LegacyFlatPayload_UpdatesTier` (`services/user-service/tests/UserService.UnitTests/Messaging/SubscriptionSyncConsumerTests.cs`, yeni; bunun için `HandleMessageAsync` (`:121`) `internal` olur ve Infrastructure projesine `InternalsVisibleTo` eklenir); `TestSubscriptionData_Sample_Decodes`.

**Kabul:** Eski ve yeni format aynı sonucu verir.

### 4.7 Subscription producer envelope'a geçsin

**Boyut:** M · **Dal:** `fix/subscription-service/event-envelope` · **Bağımlılık:** 4.6

**Sorun:** Payload'lar düz record: `services/subscription-service/src/SubscriptionService.Application/Sagas/SubscriptionSaga.cs:305-325`, `services/subscription-service/src/SubscriptionService.Application/Sagas/ChangePlanSaga.cs:276-300`, `services/subscription-service/src/SubscriptionService.Application/Commands/CancelSubscription/CancelSubscriptionHandler.cs:58-63`. Renewal'da `correlationId` yok (`services/subscription-service/src/SubscriptionService.Api/BackgroundServices/SubscriptionRenewalService.cs:162-176`).

**Yapılacaklar**
- [x] `SubscriptionService.Application` içine küçük bir `EventEnvelope` helper (yeni, camelCase serialize). Yukarıdaki yerler ve renewal bunu kullanır.
- [x] Outbox'ta bekleyen eski mesajlar 4.6 sayesinde okunur; temizlik gerekmez.

**Test:** `CreateSubscription_Success_OutboxPayloadMatchesSample`, `ChangePlan_Success_OutboxPayloadMatchesSample`.

**Kabul:** Yayınlanan her subscription mesajında altı envelope alanı vardır. Tier senkronu çalışmaya devam eder.

### 4.8 Dönem sonunda iptal ve süre bitimi event'i

**Boyut:** M · **Dal:** `fix/subscription-service/cancel-at-period-end` · **Bağımlılık:** 4.7

**Sorun:** İptal status'u hemen `Cancelled` yapıyor (`services/subscription-service/src/SubscriptionService.Application/Commands/CancelSubscription/CancelSubscriptionHandler.cs:46-48`), user-service tier'ı hemen `Free` yapıyor (`services/user-service/src/UserService.Infrastructure/Messaging/SubscriptionSyncConsumer.cs:139-148`). Renewal yalnız `Active` satırları seçiyor (`services/subscription-service/src/SubscriptionService.Infrastructure/Persistence/Repositories/SubscriptionRepository.cs:105`). Süre bitimi event yayınlamıyor (`services/subscription-service/src/SubscriptionService.Api/BackgroundServices/SubscriptionRenewalService.cs:102-107`).

**Yapılacaklar**
- [x] İptal: status `Active` kalır, yalnız `CancelledAt` ve `AutoRenew=false`. İkinci iptal (`CancelSubscriptionHandler.cs:42`) ve iptal sonrası plan değişikliği (`services/subscription-service/src/SubscriptionService.Application/Sagas/ChangePlanSaga.cs:162`) `CancelledAt != null` ile reddedilir. Mevcut renewal sorgusu satırı dönem sonunda seçer. Dönem bitene kadar yeniden abone olunamaz.
- [x] `SubscriptionRepository.cs:142-159` (`ExpireSubscriptionsAsync`): `ExecuteUpdateAsync` yerine tracked update. `SubscriptionRenewalService.cs:102-125`: her expire için `subscription.expired` outbox kaydı ekle ve `SaveChanges`'i `renewals` bloğunun dışına al; yoksa yalnız expire içeren batch kaydedilmez.
- [x] `SubscriptionSyncConsumer.cs`: `subscription.cancelled` artık tier değiştirmez; `subscription.expired` `Free` yapar. Notification'a `subscription.expired` case'i eklenir (bilinmeyen key bugün DLQ'ya gidiyor).
- [x] `infrastructure/rabbitmq/definitions.json`: `user.subscription-sync` ve `notification.subscription` için `subscription.expired` binding'i. Consumer kodu ile aynı PR'da. Yerelde binding'i yüklemek için `docker compose up rabbitmq-init`.
- [x] `services/subscription-service/src/SubscriptionService.Application/Queries/GetInvoices/GetInvoicesQuery.cs:25-33`: faturalar aktif aboneliğe göre değil kullanıcıya göre listelenir (`IInvoiceRepository` yeni metot). Süre bitince 404 dönmez.
- [x] `web/src/components/subscription/subscription-status.tsx:45`: `isCancelled` `cancelledAt != null` olur.
- [x] Eski veri (EF migration): `status='Cancelled'`, `cancelled_at IS NOT NULL`, `period_end > now()` satırları `Active` olur. Kullanıcı başına yalnız en yenisi; başka `Active` veya `PendingPayment` satırı olan kullanıcı atlanır (3.8'in unique index'i). Bu kullanıcıların tier'ı user-service DB'sinde hâlâ `Free`; yerel veride elle geri verilir.
- [x] `proto/events/subscription.subscription.expired.json` (yeni).

**Test:** `CancelSubscription_Active_KeepsStatusActive`, `ProcessExpired_CancelledAtPeriodEnd_PublishesExpired`, `HandleMessage_Cancelled_KeepsTier`, `GetInvoices_AfterExpiry_ReturnsInvoices`. Kırılanlar güncellenir: `services/subscription-service/tests/SubscriptionService.UnitTests/Commands/CancelSubscriptionHandlerTests.cs:51`, `services/subscription-service/tests/SubscriptionService.UnitTests/Integration/CriticalWriteFlowIntegrationTests.cs:270-272` ve aynı dosyadaki sahte `IInvoiceRepository` (yeni metot), `scripts/test-subscription.sh:438-442`, `:470-473` (`Cancelled` yerine `Active`).

**Kabul:** İptalden sonra dönem sonuna kadar plan ve faturalar görünür. `period_end` geçince tier `Free` olur.

### 4.9 Encoding sonucu: consumer'lar envelope okusun, gerçek alıcı

**Boyut:** S · **Dal:** `fix/notification-service/encoding-envelope` · **Bağımlılık:** 4.1, 4.4

**Sorun:** Encoding sonucu `event_id` gibi düz alanlarla geliyor (`services/encoding-service/src/messaging/models.rs:20-39`). Notification `"admin"` adlı olmayan bir kullanıcıya yazıyor (`services/notification-service/internal/consumer/encoding_consumer.go:138`, `:167`).

**Yapılacaklar**
- [x] `proto/events/encoding.job.completed.json`, `proto/events/encoding.job.failed.json` (yeni): camelCase envelope; `data` içinde bugünkü snake_case alanlar + `requested_by`.
- [x] Üç consumer ikili okuma yapar (`data` varsa envelope, yoksa düz): catalog `services/catalog-service/src/CatalogService.Infrastructure/Messaging/EncodingResultConsumer.cs:85` (`EncodingResultMessage` düz kalır, mevcut testler bozulmaz), streaming `services/streaming-service/internal/messaging/consumer.go:189-222` (Redis'e yine düz struct yazılır), notification `encoding_consumer.go:100-105`. İki Go struct'ına `requested_by` eklenir.
- [x] `encoding_consumer.go`: `UserID = requested_by`; boşsa bildirimi atla. `:173`'teki `email` kanalı kalır; adresini 4.11 çözer.

**Test:** her consumer için `..._EnvelopeSample_Decodes` ve `..._LegacyFlat_Decodes`.

**Kabul:** İki format da işlenir.

### 4.10 Encoding producer envelope ve `requested_by`

**Boyut:** S · **Dal:** `fix/encoding-service/result-envelope` · **Bağımlılık:** 4.9

**Sorun:** `requested_by` iş mesajında geliyor (`services/streaming-service/internal/messaging/publisher.go:25`) ama sonuca konmuyor.

**Yapılacaklar**
- [x] `services/encoding-service/src/messaging/models.rs:20-39`: struct düz kalır, `#[serde(default)] requested_by: String` eklenir. `services/encoding-service/src/pipeline/orchestrator.rs:158` ve `:193` bunu `job.requested_by.clone()` ile doldurur. Test'lerdeki struct literal'ları da güncellenir (`models.rs`, `services/encoding-service/src/messaging/publisher.rs:198`).
- [x] `messaging/publisher.rs:67`: struct yerine envelope serialize edilir (`serde_json::json!` ile; `eventId`, `eventType`, `timestamp`, `source`, `correlationId`, kalanlar `data`).

**Test:** `publisher.rs` içinde `encoding_result_completed_matches_sample`. Örnek dosya `CARGO_MANIFEST_DIR`'den yukarı çıkılarak runtime'da okunur. Sabit `/../../proto` yolu Docker test stage'inde çalışmaz (manifest `/build`, proto `/build/proto`). `cargo test`.

**Kabul:** Videoyu yükleyen admin "Video Hazır" bildirimini kendi listesinde görür.

### 4.11 Bildirim e-postaları gerçek adrese: notification → user-service gRPC

**Boyut:** L · **Dal:** `fix/notification-service/recipient-email` · **Bağımlılık:** 1.1, 1.3, 1.8 (SMTP ve Mailpit)

**Sorun:** Adres `userId + "@streamvault.com"` diye uyduruluyor (`services/notification-service/internal/dispatcher/dispatcher.go:81`). Oysa `proto/user/v1/user.proto:8-24` içindeki `GetUser` e-posta döndürüyor; sunucusu da çağıranı da yazılmamış. Kural 3.4 ek bilginin kaynak servise gRPC ile sorulmasını istiyor. Böylece event'lere ve JWT'ye kişisel veri girmez, repodaki gRPC de ilk gerçek kullanıcısını bulur.

**Yapılacaklar** (önce user-service, sonra notification; iki PR olabilir)
- [x] `services/user-service/src/UserService.Api/UserService.Api.csproj`: `Grpc.AspNetCore` paketi (sebebi bu çağrı) ve `<Protobuf Include="..\..\..\..\proto\user\v1\user.proto" ProtoRoot="..\..\..\..\proto" GrpcServices="Server" />`.
- [x] `services/user-service/src/UserService.Api/Grpc/UserGrpcService.cs` (yeni): yalnızca `GetUser`. `IUserRepository.GetSummaryByIdAsync` kullanır; kayıt yoksa `NotFound`, geçersiz GUID `InvalidArgument`. `ValidateToken` uygulanmaz (Kural 8.2). `services/user-service/src/UserService.Api/Program.cs`: `AddGrpc()` ve `MapGrpcService<UserGrpcService>()`.
- [x] `services/user-service/src/UserService.Api/appsettings.json`: `Kestrel:Endpoints:Http:Url` = `http://localhost:8080`, `Kestrel:Endpoints:Grpc` = `http://localhost:50056`, `Protocols: Http2`. Bu bölüm `ASPNETCORE_URLS`'i ezer; compose'da ve `scripts/run-local.sh`'te user-service için o satırı kaldır.
- [x] `services/user-service/Dockerfile:17`: `COPY src/ .` öncesine `COPY --from=proto . /proto`. Göreli yol container'da `/proto`'ya denk gelir. `services/user-service/Makefile:52`: `--build-context proto=../../proto`.
- [x] `docker-compose.yml` user-service: aşağıdaki build ve Kestrel ayarları. gRPC portu host'a açılmaz.
- [x] `scripts/generate-proto.sh`: `notification-service` için `user/v1/user.proto` bloğu (search bloğunun kopyası, `:63-86`). `services/notification-service/go.mod:76-77`: `grpc` ve `protobuf` doğrudan bağımlılık olur.
- [x] `services/notification-service/internal/userclient/client.go` (yeni): `Email(ctx, userID) (string, error)`, 2 saniye timeout. `services/notification-service/config.yaml`: `user_service.grpc_addr: localhost:50056`; compose: `NOTIFICATION_USER_SERVICE_GRPC_ADDR: user-service:50056`.
- [x] `dispatcher.go:81`: adresi küçük bir `EmailResolver` interface'i üzerinden al. Çağrıyı yalnızca kanal açık ve `EmailHTMLBody` doluysa yap. `NotFound` ise `skipped`, diğer hatada `failed`; in-app bildirim her durumda gider.
- [x] `services/notification-service/internal/dispatcher/email.go`: log'lardan `to` alanını ve hata metnindeki adresi çıkar (Kural 6.3).

```yaml
  user-service:
    build:
      context: ./services/user-service
      additional_contexts:
        proto: ./proto
    environment:
      Kestrel__Endpoints__Http__Url: http://+:8080
      Kestrel__Endpoints__Grpc__Url: http://+:50056
```

Projenin kök namespace'i de `UserService` olduğu için üretilen sınıfa takma ad verin: `using UserGrpc = StreamVault.Proto.User.V1.UserService;`, sonra `UserGrpc.UserServiceBase`.

**Test:** `GetUser_WithExistingUser_ReturnsEmail`, `GetUser_WithUnknownId_ThrowsNotFound` (`services/user-service/tests/UserService.UnitTests/Grpc/UserGrpcServiceTests.cs`, yeni). `Dispatch_ResolverFails_StillDeliversInApp`, `Dispatch_UnknownUser_SkipsEmail` (`services/notification-service/internal/dispatcher/dispatcher_test.go`, yeni, sahte resolver ile).

**Kabul:** Abone olunca Mailpit'te kullanıcının kayıtlı adresine mail görünür. `user-service` kapalıyken in-app bildirim yine gelir.

### Bu pakete almadıklarım
- Publisher confirm: 5.2. Outbox atomikliği ve `RateContent` için outbox: ayrı güvenilirlik işi.
- `eventId` ile tekrar eleme: tek replica'da düşük etki.
- Reconnect ve requeue döngüleri: 5.1, 5.3.
- `content.deleted` yayını: silme komutu yok.
- `job.queued/started` event'leri: 4.4 kararıyla gereksiz.
- Bölüm bazlı öneri feature'ları: yeni özellik.
- Ödemesiz otomatik yenileme (fatura ve ödeme kaydı yok): ödeme mock, eksik özellik.
- Eski düz format okuma kodunun silinmesi: queue'lar boşaldıktan sonra küçük bir temizlik.

---

## 5. Dayanıklılık, kullanılmayan parçalar ve sürümler

Sıra: 5.1-5.10 hata düzeltmeleri, sonra Consul (5.11) ve izleme temizliği (5.12), en son sürümler (5.13). Bağımlılığı olmayanlar herhangi bir sırada birleşebilir. gRPC'nin ilk gerçek kullanımı 4.11'dedir.

**Durum (30 Aralık 2026):** 5.1 - 5.10'un kodu `fix/platform/resilience` dalında. Testler geçti: gateway ve dört Go servisi (`-race`), catalog 129, user 86, subscription 122, encoding 82 (Redis isteyenler dahil), web 103. Web lint 0 hata, `tsc` temiz. Mac'te Docker'da denendi. `test-e2e.sh` 40/40, `upload-test-video.sh` 20/20, `test-streaming.sh` 23/23, `test-search.sh` 32/32, `test-subscription.sh` 46/46.

Çalışan sistemde denenenler:

- [x] RabbitMQ 2 dakika kapalıyken film eklendi ve abone olundu. Açılınca hiçbir servise dokunmadan 27 saniyede her şey tamamlandı; outbox deneme sayıları 0 kaldı (5.1, 5.4).
- [x] `job.new` binding'i silinince yükleme 500 dönüyor (5.2). 12 tüketici kuyruğuna gönderilen bozuk JSON bir kez DLQ'ya düşüyor (5.3).
- [x] `docker compose down` ve `up -d` sonrası izleme ilerlemesi ve kuyrukta bekleyen job duruyor (5.5).
- [x] 339 saniyelik yükleme 202, sınırı aşan dosya 413 (sınır geçici olarak 20 MB yapıldı). 29 iptalden sonraki istek 200 (5.6, 5.7).
- [x] Bozuk video tek bildirim veriyor, geçici klasör boş kalıyor. Üç job çalışırken en çok 2 ffmpeg var; servis durunca üçü de kuyruğa dönüyor ve açılınca bitiyor (5.9, 5.10).

Denenmeyenler: 10 GB'a yakın gerçek bir yükleme, RabbitMQ'nun bellek alarmı (yalnız ayrı bir container'da denendi), tarayıcıda WebSocket bildirimi (5.8 yalnız birim testiyle), 4 saatlik ffmpeg sınırı (kısa süreyle birim testinde).

**Durum (30 Aralık 2026):** 5.11 - 5.13 ve 2.4'ün kodu `chore/platform/consul-monitoring-runtimes` dalında. Testler geçti: gateway ve dört Go servisi, catalog 133, user 90, subscription 126, encoding 83, web 103. Web lint 0 hata, `tsc` temiz. On imaj yeni sürümlerle derlendi, mevcut veriyle açıldı ve kayıt sayıları değişmedi. Beş script geçti: `test-e2e.sh` 40/40, `test-search.sh` 32/32, `test-subscription.sh` 46/46, `upload-test-video.sh`, `test-streaming.sh` 23/23.

Çalışan sistemde denenenler:

- [x] Kaydı silinen servis en geç 5 saniye sonra 502 veriyor (search ve encoding 503 `degraded`), servis yeniden başlayınca düzeliyor (5.11).
- [x] Consul kapanıp açılırken bütün istekler 200. 18 container aynı anda başlatılınca sekiz servis de kendiliğinden kaydoldu (5.11).
- [x] catalog-service durunca iki dakikada "Service Down" e-postası Mailpit'e düştü, hiçbir alarm `Error` olmadı. MongoDB kapalıyken dönen 500'ler panellere hata olarak yansıdı. `TRACING_ENABLED=true` ile dokuz servisin trace'i geldi (5.12).
- [x] ffmpeg 9.1 ile yükleme, bozuk video ve encode sırasında durdurma denemeleri geçti (5.13).
- [x] Tarayıcıda giriş, sayfalar, oynatma ve kaldığı yerden devam, oynarken oturum yenileme, abonelik ve plan değişikliği, yönetim ekranından ilerleme çubuklu yükleme (5.13).
- [x] `run-local.sh gateway` sekiz servise ulaştı. macOS'ta eski Xcode ile `go run` bağlayıcı hatası veriyordu; script artık `CGO_ENABLED=0` kullanıyor (5.11).

Denenmeyenler: Promtail (imajı Docker Hub limiti yüzünden indirilemedi), Loki'nin 7 gün sonra gerçekten sildiği, Intel/AMD makinede derleme.

### 5.1 RabbitMQ bağlantısı kopunca yeniden bağlan

**Boyut:** M · **Dal:** `fix/messaging/amqp-reconnect` · **Bağımlılık:** yok

**Sorun:** Go servisleri yalnızca kanalı yeniliyor, ölü `*amqp.Connection` üzerinden (`services/notification-service/internal/consumer/consumer.go:68`, `services/streaming-service/internal/messaging/publisher.go:83`). Rust publisher da aynı durumda (`services/encoding-service/src/messaging/publisher.rs:129`).

**Yapılacaklar**
- [x] Dört Go servisine (Kural 2.1, her birine kopya) `internal/amqpconn/conn.go` (yeni) ekle. `Channel()` imzası aynı kaldığı için reconnect döngüleri değişmeden çalışır.

```go
// Conn: url string; conn atomic.Pointer[amqp.Connection]. Çağıran: go c.Run(ctx)
func (c *Conn) Run(ctx context.Context) {
	for backoff := time.Second; ctx.Err() == nil; backoff = min(backoff*2, 30*time.Second) {
		conn, err := amqp.Dial(c.url)
		if err == nil {
			closed := conn.NotifyClose(make(chan *amqp.Error, 1))
			c.conn.Store(conn)
			select {
			case <-ctx.Done(): conn.Close(); return
			case err := <-closed: log.Warn().Interface("reason", err).Msg("rabbitmq closed"); backoff = time.Second / 2
			}
		} else { log.Warn().Err(err).Msg("rabbitmq dial failed") }
		select { case <-ctx.Done(): return; case <-time.After(backoff): }
	}
}
func (c *Conn) IsClosed() bool { conn := c.conn.Load(); return conn == nil || conn.IsClosed() }
func (c *Conn) Channel() (*amqp.Channel, error) {
	if c.IsClosed() { return nil, amqp.ErrClosed }
	return c.conn.Load().Channel()
}
```
- [x] Constructor'lar `*amqpconn.Conn` alsın ve kanal açmasın. `Start` (streaming'de `publish` de), kanal `nil` ise önce `reconnect`/`recreateChannel` çağırsın; yoksa nil pointer panic olur. Yerler:
  - `services/notification-service/internal/consumer/consumer.go:21` ve `services/recommendation-service/internal/consumer/consumer.go:21`, ayrıca onları saran constructor'lar
  - `services/search-service/internal/consumer/catalog_consumer.go:36`, `services/search-service/internal/consumer/watch_consumer.go:38`
  - `services/streaming-service/internal/messaging/consumer.go:56`, `services/streaming-service/internal/messaging/publisher.go:61`
- [x] `cmd/*/main.go` içinde `amqp.Dial` yerine `amqpconn` (streaming `:96`, search `:99`, recommendation `:123`, notification `:104`). `rabbitCheckFn` durumu buradan okusun (`:142`, `:163`, `:179`, `:171`). `if rabbitConn != nil` blokları kalkar.
- [x] `services/encoding-service/src/messaging/publisher.rs`: bağlantı ve kanalı tek `Mutex` içine al. `ensure_connected()` kopan bağlantıyı yeniden kursun; publish öncesi ve arka planda birkaç saniyede bir çağrılsın (yoksa readiness bir sonraki job'a kadar unhealthy kalır). `services/encoding-service/src/main.rs:189-191` `connection()` yerine `is_connected()` kullansın. Consumer zaten yeniden bağlanıyor.

**Test:** her serviste `internal/amqpconn/conn_test.go` (yeni), `Channel_BeforeDial_ReturnsErrClosed`. Elle: `docker compose restart rabbitmq`, sonra video yükle.

**Kabul:** Broker yeniden başladıktan sonra hiçbir servisi elle başlatmadan yükleme, encode ve bildirim çalışır.

**Yapılırken değişenler**
- `Run(ctx)` yerine `amqpconn.Open(url)` ve `Close()`. Bağlantı sinyal gelince değil, kapanışın sonunda kapanır; yoksa kapanırken biten bir yükleme job'unu gönderemez.
- Servisler artık RabbitMQ olmadan da açılır ve bağlanana kadar "hazır değil" der. Önce streaming ve search çıkıyordu, diğer ikisi tüketicisiz çalışıyordu.
- `docker-compose.yml`: RabbitMQ'ya sabit `hostname: rabbitmq`. RabbitMQ verisini host adına göre klasörlüyor; rastgele adla her yeni container boş kuyruklarla açılıyor ve `docker compose down` bekleyen job'ları kaybettiriyordu.
- Tüketicilerin yeniden bağlanma beklemesi en fazla 5 sn (önce 30). İki bekleme aynı anda ilerliyordu: 65 sn'lik kesintide bağlantı geldikten 30 sn sonra başlıyorlardı.
- Rust'ta ortak kanal yok, her publish kendi kanalını açar. Ortak kanalda lapin, dönen bir mesajı başka bir job'un onayında gösterebilir.

### 5.2 Publisher confirms

**Boyut:** M · **Dal:** `fix/messaging/publisher-confirms` · **Bağımlılık:** 5.1

**Sorun:** Broker onayı beklenmiyor (`services/streaming-service/internal/messaging/publisher.go:120`, üç .NET `RabbitMqPublisher.cs`). Rust `confirm.await` yapıyor ama `confirm_select` çağrılmadığı için onay gelmiyor.

**Yapılacaklar**
- [x] `services/streaming-service/internal/messaging/publisher.go`: her yeni kanalda `Confirm(false)` ve `NotifyReturn` (buffer 1). `PublishWithDeferredConfirmWithContext(..., mandatory=true, ...)`, süre sınırlı context ile `WaitContext`. Nack ya da dönen mesaj hata sayılır.
- [x] `services/encoding-service/src/messaging/publisher.rs`: `new` ve `recreate_channel` içinde `confirm_select`; `mandatory: true`; `Confirmation::Nack(_)` ve `Ack(Some(_))` hata olsun.
- [x] .NET `RabbitMqPublisher.cs`: kanalı `CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true)` ile aç (`services/catalog-service/src/CatalogService.Infrastructure/Messaging/RabbitMqPublisher.cs:96`, `services/subscription-service/src/SubscriptionService.Infrastructure/Services/RabbitMqPublisher.cs:104`, `services/user-service/src/UserService.Infrastructure/Messaging/RabbitMqPublisher.cs:81`). Nack'te `PublishAsync` exception atar.
- [x] `mandatory: true`: catalog (`:67`) ve user (`:52`). Subscription (`:62`) `false` kalır: `subscription.renewed` ve `subscription.payment.processed` bilerek tüketicisiz (4.7), `true` olursa outbox bunları dead-letter yapar.

**Test:** `PublishEncodingJob_WhenNacked_ReturnsError` (kanal için küçük bir interface ve sahtesi gerekir).

**Kabul:** `job.new` binding'i silinince upload 202 yerine hata döner.

**Yapılırken değişenler**
- Onay bekleme süresi sınırlı: streaming, catalog ve subscription 5 sn, user 3 sn (puan verme isteği bekliyor, gateway 5 sn'de kesiyor), Rust 10 sn.
- `NotifyReturn` buffer'ı 1 değil 16; dolu buffer bütün bağlantıyı durdurur.
- .NET: onay süresi dolunca bir sonraki deneme önce exchange'i bildirir. Yoksa bellek alarmındaki broker'a her turda bir kopya daha gidiyordu (60 sn'de 7 kopya, şimdi 2).
- `watch.completed` gönderilemezse Redis'teki tekrar anahtarı silinir, sonraki ilerleme kaydı yeniden dener. Önce izleme 24 saat boyunca kayboluyordu.
- Kalan sınır: onayı geciken mesaj yine de ulaşabilir, yani bir olay iki kez gelebilir. Tüketicilerde `eventId` kontrolü yok.

### 5.3 Bozuk mesaj DLQ'ya, geçici hata sınırlı retry

**Boyut:** M · **Dal:** `fix/messaging/bounded-retry` · **Bağımlılık:** yok

**Sorun:** Her hata `requeue: true` ile sıcak döngüye giriyor (`services/catalog-service/src/CatalogService.Infrastructure/Messaging/EncodingResultConsumer.cs:99`, `services/user-service/src/UserService.Infrastructure/Messaging/SubscriptionSyncConsumer.cs:106`).

**Yapılacaklar**
- [x] `EncodingResultConsumer.cs` ve `SubscriptionSyncConsumer.cs`: `JsonException` hemen `requeue: false` (catalog'daki `null` kontrolü `:86-90` zaten böyle). Diğer hatalar 1s, 5s, 15s, 60s aralıkla tekrar denensin, sonra `requeue: false`. Shutdown iptalinde ack/nack yapma.
- [x] Go: her servise küçük bir `retry.go` (yeni) ekle; `Nack(false, true)` yerine işlemi bununla sar, tükenince `Nack(false, false)`. `ctx` iptalinde ack/nack yapmadan çık. Yerler:
  - `services/search-service/internal/consumer/catalog_consumer.go:173,193`, `services/search-service/internal/consumer/watch_consumer.go:162`
  - `services/streaming-service/internal/messaging/consumer.go:219`
  - `services/recommendation-service/internal/consumer/catalog_consumer.go:130`, `services/recommendation-service/internal/consumer/rating_consumer.go:135`, `services/recommendation-service/internal/consumer/watch_consumer.go:142`
  - `services/notification-service/internal/consumer/encoding_consumer.go:150,179`, `services/notification-service/internal/consumer/subscription_consumer.go:143,169,195`
- [x] Topology değişmez. README'ye not: DLQ'lar `streamvault.dead-letters` ve `encoding.dead-letters`; eski bozuk mesajlar yönetim arayüzünden purge edilebilir.

**Test:** `HandleMessage_WithInvalidJson_DeadLetters`, `Retry_WhenAlwaysFailing_StopsAfterLimit` (bekleme süresi parametre olsun, Kural 9.2).

**Kabul:** Elle gönderilen bozuk JSON bir kez loglanır ve DLQ'da görünür.

**Yapılırken değişenler**
- notification-service: `Dispatch` ikiye ayrıldı. E-posta bir kez gönderilir, yalnız kayıt (`Save`) tekrar denenir. Önce kayıt hatası e-postayı da tekrarlatırdı. Servis tam o sırada kapanırsa e-posta yine iki kez gidebilir.
- Bildirim kimliği kayıttan önce verilir. Önce WebSocket mesajlarında kimlik hep sıfırdı.

### 5.4 Outbox backoff (catalog, subscription)

**Boyut:** S · **Dal:** `fix/messaging/outbox-backoff` · **Bağımlılık:** yok

**Sorun:** Catalog 3 denemeden sonra satırı sonsuza kadar bırakıyor (`services/catalog-service/src/CatalogService.Infrastructure/Messaging/OutboxProcessor.cs:15`, `services/catalog-service/src/CatalogService.Infrastructure/Persistence/Repositories/OutboxRepository.cs:25`). Subscription yaklaşık 15 saniyelik kesintide dead-letter yapıyor (`services/subscription-service/src/SubscriptionService.Infrastructure/Persistence/Repositories/OutboxRepository.cs:62`, `services/subscription-service/src/SubscriptionService.Api/appsettings.json:28`).

**Yapılacaklar**
- [x] `services/catalog-service/src/CatalogService.Domain/Entities/OutboxMessage.cs`: `NextAttemptAt`, `DeadLetteredAt` ekle. Catalog `OutboxRepository.cs:23-25` filtresi `RetryCount < 3` yerine bu iki alana baksın.
- [x] `OutboxProcessor.cs:83-113`: üstel bekleme (tavan 5 dk). Bağlantı hatası (`BrokerUnreachableException`, `AlreadyClosedException`) deneme sayılmasın, tur bitsin; diğer hatalarda 10 denemeden sonra `DeadLetteredAt` yaz ve logla.
- [x] Subscription `services/subscription-service/src/SubscriptionService.Api/BackgroundServices/OutboxProcessorService.cs:147`: bağlantı hatasında retry artırma. `MaxRetryCount` 10 olsun.
- [x] Yerel veri: catalog'da takılı satırlar yeni filtreyle tekrar yayınlanır. Deploy'dan önce sil: `db.outbox_messages.deleteMany({processedAt: null, retryCount: {$gte: 3}})` (alan adlarını `mongosh`'ta kontrol et).

**Test:** `ProcessOutbox_WhenBrokerDown_DoesNotConsumeRetries` (iki serviste).

**Kabul:** RabbitMQ 2 dakika kapalı kalıp açılınca bekleyen event'ler gider.

**Yapılırken değişenler**
- Bağlantı hatalarına `TimeoutException` da eklendi: yanıt vermeyen broker mesajın hatası değil.
- 5 dk tavanı catalog'da. Subscription'ın 60 sn tavanı ve `next_attempt_at` alanı zaten vardı, migration gerekmedi.
- Yerelde takılı satır yoktu, `deleteMany` adımı çalıştırılmadı.

### 5.5 Redis: kalıcı volume ve `noeviction`

**Boyut:** S · **Dal:** `fix/redis/persist-progress` · **Bağımlılık:** yok

**Sorun:** `/data` için named volume yok (`docker-compose.yml:53-54`) ve `allkeys-lru` izleme ilerlemesini silebilir (`infrastructure/redis/redis.conf:10`).

**Yapılacaklar**
- [x] `docker-compose.yml:53-54`'e `redis_data:/data`, `volumes:` (`:696`) altına `redis_data:` ekle. `infrastructure/redis/redis.conf`: `dir /data`, `appendonly yes`, `maxmemory-policy noeviction`.
- [x] Neden `noeviction`: progress key'lerinin TTL'i var, `volatile-lru` onları korumaz. İkinci Redis bu ölçekte gereksiz. Dolarsa yazmalar açıkça hata verir; rate limiter zaten fail-open.
- [x] Mevcut yerel veri (anonim volume) taşınmaz, ilerleme bir kez sıfırlanır. 4.4'teki `scripts/backfill-video-status.sh` Redis'teki `stream-info:*` kayıtlarını okuyor; bu görevden **önce** çalıştır.

**Test:** Progress kaydet, `docker compose down && docker compose up -d`, tekrar oku.

**Kabul:** İlerleme korunur.

**Yapılırken değişen:** Bu Mac'te veri taşındı, ilerleme sıfırlanmadı. Yeni Redis bir kez eski verinin kopyasını tutan geçici bir Redis'in replikası yapıldı. Eski anonim volume duruyor.

### 5.6 Upload süre ve boyut limitleri

**Boyut:** M · **Dal:** `fix/streaming-service/upload-timeouts` · **Bağımlılık:** yok (gateway ve streaming aynı PR)

**Sorun:** 30s okuma limiti (`services/streaming-service/config.yaml:4`, `services/streaming-service/cmd/streaming/main.go:158`), gateway'de 60s context (`gateway/config.yaml:66`, `gateway/internal/proxy/router.go:236`) ve 300s server limiti (`gateway/config.yaml:3-4`) büyük upload'ı keser. `max_file_size` hiç uygulanmıyor.

**Yapılacaklar**
- [x] `gateway/config.yaml` ve `services/streaming-service/config.yaml`'a `upload.timeout: 30m`, iki servisin `internal/config/config.go` dosyasına alanı ve pozitiflik kontrolünü ekle (K2). `services/streaming-service/internal/handler/upload.go:121`'deki sabit 30 dakika bunu kullansın. Testlerdeki `UploadConfig` değerlerine `Timeout` ver.
- [x] `upload.go` `ServeHTTP` başında `http.NewResponseController(w)` ile `SetReadDeadline` ve `SetWriteDeadline`; hata dönerse logla.
- [x] `services/streaming-service/internal/middleware/logging.go:11` `responseRecorder`'a `Unwrap()` ekle. Yoksa deadline ayarı `not supported` döner.
- [x] `r.Body = http.MaxBytesReader(w, r.Body, max+1<<20)`; `*http.MaxBytesError` için 413. `content_id` okumasını (`upload.go:67`) da sınırla (Kural 8.4).
- [x] `gateway/internal/proxy/router.go`: `/api/stream/upload` için ayrı `Route` (`Streaming: true`, `Upload: true`). Context timeout ve breaker uygulanmasın, bulkhead kalsın, aynı deadline'lar ayarlansın. `gateway/internal/proxy/router_test.go:9` (14 → 15 route) ve `:35` (streaming route 2 → 3) güncellenir.
- [x] `web/src/lib/api/streaming.ts:73`: `timeout` 5 dk yerine 30 dk.

**Test:** `Upload_WhenBodyExceedsLimit_Returns413`, `Upload_WithSlowBody_Succeeds` (kısa server timeout ile); elle `curl --limit-rate` ile 2 dakikadan uzun upload.

**Kabul:** 5 dakikadan uzun süren upload 202 döner; limit üstü 413 döner.

**Yapılırken değişenler**
- Upload yolunda context süresi var, ama `upload.timeout` kadar. Hiç olmasaydı yanıt vermeyen bir servis bulkhead'deki yeri sonsuza kadar tutardı.
- `gateway/cmd/gateway/main.go`: otelhttp'ye isteğin kopyası verilir. Yoksa gateway 413'ten sonra bağlantıyı açık tutuyor ve dosyanın kalanını yeni istek sanıyordu.
- Geçici dosyanın adı açılır açılmaz silinir, böylece servis yükleme sırasında ölürse diskte artık kalmaz.

### 5.7 Circuit breaker: client iptali ve resolve hatası

**Boyut:** S · **Dal:** `fix/gateway/breaker-client-cancel` · **Bağımlılık:** yok

**Sorun:** İptal edilen istek 502/hata sayılıyor (`gateway/internal/proxy/router.go:241-259`). Ayrıca resolve hata verirse hiçbir şey yazılmıyor, client boş 200 alıyor (`router.go:242-245`, `:274`).

**Yapılacaklar**
- [x] `router.go`: `proxy.ServeHTTP` sonrası, status'a bakmadan önce `errors.Is(req.Context().Err(), context.Canceled)` ise `errClientAborted` döndür. `http.ErrAbortHandler` panic'ini `fn` içinde yakala: client iptaliyse `errClientAborted`, değilse normal hata; `Execute` sonrası panic'i yeniden fırlat.
- [x] `gateway/internal/resilience/resilience.go:50`: `Settings.IsSuccessful` bu hatayı başarılı saysın.
- [x] Resolve ya da proxy kurma hatasında 502 yaz (Kural 5.4).

**Test:** `ResilientHandler_WhenClientCancels_KeepsBreakerClosed`, `ResilientHandler_WhenResolveFails_Returns502`.

**Kabul:** Art arda 10 iptal sonrası sonraki istek 200 döner.

**Yapılırken değişenler**
- `IsSuccessful` yerine gobreaker'ın `IsExcluded`'ı. Başarı sayılsaydı iptaller hata sayacını sıfırlar ve yarı açık devreyi kapatabilirdi.
- `middleware/recovery.go`: `http.ErrAbortHandler`'ı yutmaz. Yoksa yarım kalan yanıt istemciye tamammış gibi görünürdü.

### 5.8 WebSocket hub race

**Boyut:** S · **Dal:** `fix/notification-service/hub-race` · **Bağımlılık:** yok

**Sorun:** `SendToUser` map'i kilitsiz geziyor ve kapanmış kanala yazabilir (`services/notification-service/internal/websocket/hub.go:100-119`).

**Yapılacaklar**
- [x] `hub.go:93`: döngü boyunca `mu.Lock` tut (gönderimler zaten non-blocking). Silme, `close` ve gauge `Dec` tek bir `removeLocked(client)` içinde olsun; `:71-82` de onu kullansın.
- [x] `hub.go:184-185`: `WriteControl` kullan. `Close()` (`:164`), `Run` bitince kapanan bir `stopped` kanalını beklesin.

**Test:** `SendToUser_WhileUnregistering_DoesNotPanic`, `go test -race ./internal/websocket/`.

**Kabul:** `-race` temiz.

### 5.9 Encoding: job başına tek `failed` event, geçici dosyalar

**Boyut:** M · **Dal:** `fix/encoding-service/retry-semantics` · **Bağımlılık:** yok

**Sorun:** Her deneme `job.failed` yayınlıyor (`services/encoding-service/src/pipeline/orchestrator.rs:193-211`). Publish hatası tüm encode'u tekrarlatıyor ve `job_dir`'i bırakıyor (`:173-174`).

**Yapılacaklar**
- [x] `services/encoding-service/src/messaging/consumer.rs:20-22` `JobProcessor` trait'ine boş default'lu `on_failed` ekle; `consumer.rs:414-431` retry'lar bitince bir kez çağırsın. `orchestrator.rs:193-211` failure publish'i oraya taşınır.
- [x] `EncodingError::Validation` kalıcıdır: `consumer.rs:221-235` retry yapmasın.
- [x] Completed publish (`orchestrator.rs:173`) kendi içinde birkaç kez denensin. Yine olmazsa ayrı bir `EncodingError::Publish` dönsün: pipeline tekrar koşmaz, `on_failed` çağrılmaz, job DLQ'ya gider.
- [x] `job_dir` temizliği her çıkışta çalışan drop guard olsun. `services/encoding-service/src/main.rs:180` sonrasında `temp_dir` artıkları silinsin.

**Test:** `run_publishes_failed_once_after_retries`, `run_does_not_retry_validation_error`; `orchestrator.rs:356` `process_with_failing_download_publishes_failure` testi `on_failed`'e göre değişir. `cargo test`.

**Kabul:** Bozuk dosya için tek `job.failed` ve tek bildirim oluşur.

**Yapılırken değişenler**
- ffprobe'un okuyamadığı dosya artık `Validation` hatası. Önce `FFprobe` hatasıydı ve dört kez denenirdi. ffprobe bir sinyalle ölürse (örneğin bellek bitince) hata dosyadan sayılmaz ve yine denenir.
- Publish denemeleri publisher'ın içinde, `job.failed` da aynı denemeleri kullanır (`max_retries`, `retry_delay_secs`).
- Redis'teki "failed" durumu da son denemeden sonra yazılır.

### 5.10 Encoding: ffmpeg limiti, süreler, kapanış

**Boyut:** M · **Dal:** `fix/encoding-service/limits-shutdown` · **Bağımlılık:** 5.9

**Sorun:** ffmpeg limiti job başına (`services/encoding-service/src/pipeline/transcoder.rs:19,58`), ack timeout 30 dk (`infrastructure/rabbitmq/rabbitmq.conf:19`), Compose 10s sonra SIGKILL atıyor (`docker-compose.yml:352`).

**Yapılacaklar**
- [x] `transcoder.rs`: semaphore `Transcoder` alanı olsun. `services/encoding-service/config.toml` `[encoding]`: `max_concurrent_ffmpeg = 2`, `ffmpeg_timeout_secs = 3600`. `EncodingConfig` (`services/encoding-service/src/config.rs:58-63`, doğrulama `:128`), `Transcoder::new` (`services/encoding-service/src/pipeline/orchestrator.rs:48`) ve test config'i (`orchestrator.rs:289`) güncellenir. 1.4 henüz birleşmediyse `set_default` da ekle.
- [x] Hata mesajında stderr'in başını değil sonunu tut (`transcoder.rs:298`).
- [x] `infrastructure/rabbitmq/definitions.json:474` `policies`: `encoding.jobs` için `"consumer-timeout"`. Queue argümanı değişmediği için queue silmek gerekmez. 2.11 ile yapıldı; süre 4 değil 24 saat (`86400000`), çünkü 10 mesaj 2 yer için sırada bekliyor.
- [x] `transcoder.rs:64-129`: `tokio::spawn` yerine `JoinSet` (future düşünce ffmpeg de ölsün); sonuçları kalite sırasına göre diz. `services/encoding-service/src/messaging/consumer.rs:414`: shutdown gelince job future'ını bırak, `requeue: true` nack yap.
- [x] `docker-compose.yml` encoding servisine `stop_grace_period: 90s`.

**Test:** `transcode_all_respects_global_ffmpeg_limit`. Elle: encode sırasında `docker compose stop encoding-service`.

**Kabul:** İki job aynı anda en fazla 2 ffmpeg çalıştırır; stop sonrası job yeniden kuyruğa döner.

**Yapılırken değişenler**
- `ffmpeg_timeout_secs` 3600 değil 14400: iki saatlik bir film 3 CPU ile bir saate sığmayabilir ve her denemede başarısız olurdu. Süreyi aşan transcode tekrar denenmez (`EncodingError::TranscodeTimeout`); yoksa takılan bir dosya yeri 16 saat tutardı.
- `JoinSet` yerine `try_join_all`: sonuçlar kalite sırasında kalır, ilk gerçek hata döner.
- Küçük resim (thumbnail) ffmpeg'i sınıra dahil değil, birkaç saniye sürüyor.
- Bağlantı kopunca da çalışan job'lar bırakılır: broker mesajı zaten kuyruğa geri koymuştur.

### 5.11 Gateway adresleri gerçekten Consul'dan çözsün

**Boyut:** M · **Dal:** `fix/gateway/consul-resolution` · **Bağımlılık:** 5.7, 1.1, 1.2

**Sorun:** Statik URL her zaman kazanıyor (`gateway/internal/discovery/resolver.go:44`) ve sekiz servisin URL'i dolu (`gateway/config.yaml:19-43`). Consul kaydı yönlendirmede hiç kullanılmıyor.

**Yapılacaklar**
- [x] Kayıtlardaki health check `/health/ready` yerine `/health/live` olsun. Bugün 60s hazır olmayan servis kayıttan siliniyor ve bir daha kaydolmuyor (ör. `services/search-service/internal/discovery/consul.go:45-48`). Yerler: dört Go `internal/discovery/consul.go`, `services/encoding-service/src/consul.rs:67`, üç .NET servisinde `src/*.Infrastructure/Discovery/ConsulRegistrationSettings.cs:7` ve `tests/*.UnitTests/Configuration/ConsulRegistrationSettingsTests.cs:24`.
- [x] `gateway/config.yaml`: `services` girdileri ve `health_path` kalsın (`gateway/internal/health/handler.go` bunları geziyor), `url: ""` olsun. Boş URL zaten atlanıyor (`resolver.go:28`). 1.2'nin eklediği "her `url` dolu" kontrolünü `validate`'ten sil.
- [x] 1.1'in compose'a yazdığı sekiz `GATEWAY_<AD>_SERVICE_URL` satırını sil (bugünkü `docker-compose.yml:218-220` dahil). Env override yalnız host'ta çalıştırma için kalır: Consul'daki adresler host'tan çözülmediği için `scripts/run-local.sh` (1.9) gateway için sekizini de versin.

**Test:** `Resolve_WithoutStaticURL_UsesConsul`, `Resolve_WithOverride_SkipsConsul`; `gateway/internal/config/config_test.go`'da 1.2'nin URL testlerini güncelle.

**Kabul:** Servis Consul'dan deregister edilince (`PUT /v1/agent/service/deregister/<ad>`) gateway 502 verir, servis yeniden başlayınca düzelir. (Stack açılışında ilk health check'e kadar kısa süreli 502 normaldir.)

**Yapılırken değişenler**
- Consul'daki kimlik artık servis adı. .NET servisleri her açılışta rastgele bir ek kullanıyordu ve `deregister/<ad>` onları bulamıyordu.
- Kayıt arka planda yapılır ve Consul kabul edene kadar 5 saniyede bir yeniden denenir. Eskiden Consul geç açılırsa servis hiç kaydolmuyordu: bu iş başlamadan önce çalışan sistemde sekiz servisten yalnız catalog kayıtlıydı.
- `DeregisterCriticalServiceAfter` kaldırıldı. Servis yalnız açılışta kaydolduğu için, uzun bir kesintide silinen kayıt geri gelmezdi.
- Gateway adresleri 5 saniye saklar. Consul yanıt vermezse son bilinen adresi kullanır; Consul "sağlıklı kayıt yok" derse adresi unutur.
- Adres devre kesiciden önce çözülür. Yoksa kayıtsız bir servis kesiciyi açar ve servis döndükten sonra da 30 saniye 503 verirdi.
- Search, recommendation, notification ve encoding için yanıt 502 değil, önceden de var olan 503 `degraded` yanıtıdır.

### 5.12 İzleme temizliği: Jaeger, metrik adları, alarmlar

**Boyut:** S · **Dal:** `chore/observability-cleanup` · **Bağımlılık:** 1.8 (Grafana SMTP ayarı ve Mailpit)

**Sorun:** Jaeger config'i etkisiz (`docker-compose.yml:571`). .NET `http_requests_received_total` ve `code` üretiyor, paneller başka ad bekliyor. İki gauge hiç set edilmiyor (`services/encoding-service/src/metrics.rs:48`, `services/search-service/internal/metrics/metrics.go:96`).

**Yapılacaklar**
- [x] `observability/jaeger/jaeger-config.yml` ve mount'u (`docker-compose.yml:570-571`) sil.
- [x] `observability/prometheus/prometheus.yml` üç .NET job'ında `metric_relabel_configs`: adı `http_requests_total`, `code` etiketini `status` yap.
- [x] Hata oranı sorgularını `http_requests_total{status=~"5.."}` üzerinden yaz: `observability/grafana/provisioning/dashboards/gateway-dashboard.json:104`, `observability/grafana/provisioning/dashboards/services-overview.json:79,235,343`, `observability/grafana/provisioning/alerting/rules.yml:19`.
- [x] İki boş paneli (`observability/grafana/provisioning/dashboards/streaming-dashboard.json:141`, `observability/grafana/provisioning/dashboards/business-dashboard.json:143`) ve metrik tanımlarını (encoding `metrics.rs:48`, search `metrics.go:96,116`) sil.
- [x] `rules.yml:14-59,80,125`: sorgular `instant: true`, oran `$A / $B * 100`, ayrı threshold adımı.
- [x] E aşamasında bulundu: `gateway/internal/metrics/metrics.go` `gateway_active_connections`'ı `defer` ile düşürmüyor, yarıda kesilen her yanıtta sayaç bir fazla kalıyor. İstemcinin iptal ettiği istek de logda ve HTTP metriğinde 502 görünüyor.

**Test:** `observability` profilini aç, bir .NET servisini durdur.

**Kabul:** Panellerde .NET trafiği görünür. "Service Down" alarmı Mailpit'e düşer; hiçbir alarm `Error` durumunda değildir.

**Yapılırken değişenler**
- Üç .NET servisinde `UseHttpMetrics`, `UseExceptionHandling`'den önce çalışıyor. Ters sırada hatalı yanıtlar metriğe 200 olarak yazılıyordu, yani hata oranı .NET için hep %0 kalırdı.
- P99 alarmı servis başına hesaplanır; WebSocket ve yükleme istekleri doğal olarak uzun sürdüğü için dışarıda.
- İstemcinin iptal ettiği istek gateway'de ve üç .NET servisinde 499 olarak kaydedilir. Go servisleri bunu hâlâ 500 sayıyor (search-service'te denendi); web yalnız sayfadan ayrılınca istek iptal ettiği için etkisi küçük.
- Devre kesici paneli her satırda "gateway ()" yazıyordu ve ilk açılmaya kadar boştu; artık servis adını ve baştan itibaren "CLOSED" durumunu gösteriyor.
- Hiç yazılmayan üçüncü bir gauge da silindi: `encoding_ffmpeg_cpu_usage`.

### 5.13 Desteği biten runtime'ları yükselt

**Boyut:** L · **Dal:** `chore/upgrade-runtimes` · **Bağımlılık:** 2.4

**Sorun:** .NET 8, Node 20, Go 1.24/1.25 ve Alpine 3.19/3.21 destek dışı.

**Yapılacaklar** (üç ayrı PR)
- [x] Go: tüm `go.mod:3` ve Dockerfile'lar tek güncel sürüme (uygulama anında desteklenen, 1.26+); Alpine güncel (3.23+), encoding dahil (`services/encoding-service/Dockerfile:5,50`).
- [x] .NET 10: tüm `*.csproj` `TargetFramework`, üç Dockerfile'ın `sdk`/`aspnet` imajları, Microsoft/EF paketleri. .NET 10 imajları Ubuntu tabanlı; `apt-get`/`useradd` adımlarını doğrula.
- [x] Node 24: `web/Dockerfile:2,8,21`; `npm audit` sonrası gerekli paket güncellemeleri. README'deki sürüm numaralarını da güncelle.

**Test:** Bütün servislerin birim testleri ve `docker compose up --build` ile uçtan uca smoke test.

**Kabul:** Repoda destek dışı base image kalmaz; testler geçer.

**Yapılırken değişenler**
- Seçilen sürümler: Go 1.27.5, Alpine 3.25, .NET 10.0.16, Node 24, Next.js 16.5.3, Rust 1.101. Rust önce 1.93'te kalmıştı; güncel AWS kütüphaneleri en az 1.94.1 istediği için güvenlik güncellemesiyle yükseltildi.
- `next` için kritik npm uyarısı kapandı. `npm audit` 23 uyarıdan 0'a indi.
- MongoDB sürücüsü 2.x'ten 3.14.2'ye geçti (2.x'in açıkları var). Kendi trace'lerini ürettiği için `MongoActivityEventSubscriber` silindi.
- EF Core 9 ve sonrası provider'ı ayrı bir kayıtta tutuyor; `user-service` entegrasyon testlerinin `CustomWebApplicationFactory`'si onu da siliyor. Testler `Jwt__Secret` verilince 6/7 geçiyor, kalan biri eski beklenti (2.1).
- MediatR 12 ve FluentAssertions 7 bilerek kaldı: güncel sürümler ticari lisanslı.
- Kütüphane açıkları ayrı PR'larla kapatıldı:
  - Go: `govulncheck` kullanılan kodda 29 açık buluyordu, şimdi 0.
  - Rust: `Cargo.lock`'ta 51 kayıt vardı, 4 kaldı. Üçü "bakımı bırakıldı" notu; dördüncüsü `opentelemetry_sdk`'nin kullanılmayan baggage kısmında.
  - .NET: AutoMapper 13'ün açığı (NU1903) yalnız ticari sürümde düzeltildi, bu yüzden kütüphane kaldırıldı. `user-service` ve `subscription-service` onu zaten kullanmıyordu; `catalog-service`'te yerine `DtoMappings` geldi.

**Bilinen eksikler**
- `httputil.ReverseProxy.Director` Go 1.26'dan beri önerilmiyor. İstemci `Connection: X-User-Id` gönderirse gateway'in eklediği kimlik header'ı düşüyor. Çalışan sistemde denendi: servisler bu isteği 400 veya 401 ile reddediyor, yani güvenlik açığı değil. `Rewrite`'a geçmek uyarıyı giderir; header sorunu için `X-User-Id` ve `X-User-Role` orada `pr.In`'den yeniden yazılmalı.
- Compose'daki altyapı imajları (Consul 1.17, RabbitMQ 3.13, Promtail, Elasticsearch 8.12) eski; bu görevin dışında.

### Bu pakete almadıklarım
- Search'ün catalog'dan belgeyi gRPC ile çekmesi: 4.2 event'e gerekli alanları koyuyor, 4.11 gRPC'yi zaten kullanıyor. İstenirse sonraki adım.
- Çağıranı olmayan diğer gRPC sunucuları: portlar `127.0.0.1`'e alınınca (1.1) zararsız; silmek ayrı karar.
- Consumer idempotency (`eventId` ile): retry ve redelivery sayaçları şişirebilir; ayrı iş.
- Catalog outbox atomikliği (Mongo transaction): replica set ister.
- Presigned MinIO upload: büyük değişiklik (K10).
- TTL retry queue, DLQ alarmı: topology ve plugin işi, şimdilik gereksiz.
- Trace'in mesaj adımlarında kopması: öğrenme için ayrı iş.
- Go servislerindeki tekrar eden kod: ortak modül Kural 2.1'e aykırı (K9).
- Recommendation'ın tüm tabloyu okuması ve "ilgilenmiyorum" hatası; trending cache'in `limit`'i yok sayması: ayrı iş.
