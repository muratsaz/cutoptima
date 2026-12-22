# CutOptima Backend API (.NET 8 — Faz 2)

Clean Architecture (`Domain`, `Application`, `Infrastructure`, `API`) yapısında geliştirilmiş, MS SQL Server (EF Core) ve Python `solver-service` entegreli kurumsal kesim optimizasyon API'si.

---

## 1. Gerekli Yapılandırma Alanları

Kaynak dosyalarındaki (`appsettings.json` / `appsettings.Development.json`) gizli anahtar ve parolalar bilerek boş bırakılmıştır. Çalıştırmadan önce ortam değişkenleri veya `dotnet user-secrets` ile sağlanmalıdır:

| Yapılandırma Anahtarı | Zorunlu | Açıklama |
|---|:---:|---|
| `ConnectionStrings__DefaultConnection` | Evet | MS SQL Server bağlantı dizesi |
| `Jwt__SecretKey` | Evet | En az 32 karakterli, örnek/yer tutucu olmayan imzalama anahtarı (eksik veya bilinen örnek değerde uygulama başlamayı reddeder) |
| `Jwt__Issuer` / `Jwt__Audience` | Hayır | Varsayılan: `CutOptima.Api` / `CutOptima.Client` |
| `Jwt__AccessTokenMinutes` / `Jwt__RefreshTokenDays` | Hayır | Varsayılan: `30` dk / `7` gün |
| `SolverService__BaseUrl` | Evet | Python `solver-service` adresi (örn. `http://localhost:8001`) |
| `SolverService__ApiKey` | Opsiyonel | Python servisi `REQUIRE_API_KEY=true` ise `X-Api-Key` başlığına eklenir |
| `SolverService__TimeoutSeconds` | Hayır | Tek çağrı HTTP zaman aşımı (varsayılan `30`) |
| `SolverService__MaxRetries` | Hayır | Yalnızca geçici taşıma/502-503-504 hatalarında tekrar sayısı (varsayılan `2`) |
| `SolverService__MaxConcurrentRequests` | Hayır | Eşzamanlı Solver çağrı sınırı (`SemaphoreSlim`, varsayılan `4`) |
| `SeedUsers__AdminPassword` | Geliştirme | Geliştirme seed kullanıcısı `admin` parolası |
| `SeedUsers__PlannerPassword` | Geliştirme | Geliştirme seed kullanıcısı `planner` parolası |
| `SeedUsers__OperatorPassword` | Geliştirme | Geliştirme seed kullanıcısı `operator` parolası |

Örnek yerel yapılandırma (PowerShell):

```powershell
$env:ConnectionStrings__DefaultConnection="Server=localhost;Database=CutOptimaDb;Trusted_Connection=True;TrustServerCertificate=True;"
$env:Jwt__SecretKey="<EN_AZ_32_KARAKTER_GUVENLI_ANAHTAR>"
$env:SolverService__BaseUrl="http://localhost:8001"
$env:SolverService__ApiKey="<SOLVER_API_KEY>"
$env:SeedUsers__AdminPassword="<ADMIN_PASSWORD>"
$env:SeedUsers__PlannerPassword="<PLANNER_PASSWORD>"
$env:SeedUsers__OperatorPassword="<OPERATOR_PASSWORD>"
```

---

## 2. Rol Bazlı Yetki Tablosu (RBAC)

| Uç Nokta | Anonim | `Operator` | `Planner` | `Admin` |
|---|:---:|:---:|:---:|:---:|
| `GET /health` | ✅ | ✅ | ✅ | ✅ |
| `POST /api/auth/login`, `POST /api/auth/refresh` | ✅ | ✅ | ✅ | ✅ |
| `POST /api/auth/logout`, `GET /api/auth/me` | ❌ 401 | ✅ | ✅ | ✅ |
| `GET /api/materials`, `GET /api/machine-profiles` | ❌ 401 | ✅ | ✅ | ✅ |
| `POST/PUT/DELETE /api/materials`, `/api/machine-profiles` | ❌ 401 | ❌ 403 | ❌ 403 | ✅ |
| `GET /api/stocks`, `GET /api/orders` | ❌ 401 | ✅ | ✅ | ✅ |
| `POST/PUT/DELETE /api/stocks`, `/api/orders` | ❌ 401 | ❌ 403 | ✅ | ✅ |
| `GET /api/cutting-jobs`, `GET /api/cutting-jobs/{id}` | ❌ 401 | ✅ | ✅ | ✅ |
| `POST /api/cutting-jobs/optimize` | ❌ 401 | ❌ 403 | ✅ | ✅ |

---

## 3. SQL Server Migration, Seed ve Çalıştırma Komutları

### Migration Uygulama (Boş Veritabanı Dahil)
```powershell
cd backend
dotnet ef database update --project src/CutOptima.Infrastructure --startup-project src/CutOptima.Api
```
*İlk migration adı:* `20261221133456_InitialCreate`

### Python Solver Servisini Başlatma
```powershell
cd solver-service
$env:REQUIRE_API_KEY="true"
$env:SOLVER_API_KEY="<SOLVER_API_KEY>"
.\.venv\Scripts\python.exe -m uvicorn app.main:app --host 127.0.0.1 --port 8001
```

### Backend API'yi Başlatma (Development modunda idempotent seed otomatik çalışır)
```powershell
cd backend
dotnet run --project src/CutOptima.Api --launch-profile http
```
Dinlenen adres: `http://localhost:5249`  
Swagger UI: `http://localhost:5249/swagger` (JWT Bearer destekli)  
Health Check: `http://localhost:5249/health`

---

## 4. Test Komutları

### Backend xUnit Test Paketi (Gerçek SQL Server + Canlı Python Entegrasyonu)
```powershell
cd backend
dotnet test CutOptima.sln --logger "console;verbosity=normal"
```

### Faz 1 Python `pytest` Paketi
```powershell
cd solver-service
.\.venv\Scripts\pytest.exe -v
```

---

## 5. Örnek API İstekleri

Çalıştırılabilir HTTP şablonları [CutOptima.Api.http](src/CutOptima.Api/CutOptima.Api.http) dosyasında yer alır.
