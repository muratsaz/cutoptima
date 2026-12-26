# CutOptima — Industrial 1D Roll Slitting & 2D Guillotine Cutting Optimization Platform

[![CutOptima CI](https://github.com/muratsaz/cutoptima/actions/workflows/ci.yml/badge.svg)](https://github.com/muratsaz/cutoptima/actions/workflows/ci.yml)

**CutOptima**, ambalaj, tekstil, kağıt, cam, metal ve ahşap fabrikalarındaki iki temel endüstriyel kesim problemini (**1D Rulo Dilimleme** ve **2D Levha Giyotin Kesimi**) gerçek saha kısıtlarıyla tek kurumsal platformda çözen, fire ve maliyeti minimize eden, stok/artık (remnant) geri kazanımı ve vektörel operatör üretim emri (PDF) sunan tam yığın (full-stack) optimizasyon sistemidir.

---

## Sistem Mimarisi

```mermaid
flowchart TB
    User["Planlamacı / Operatör / Admin (Tarayıcı)"]
    FE["Frontend — React 19 + TypeScript + Vite + Tailwind + SVG + Recharts<br/>(Nginx Reverse Proxy :5173)"]
    API[".NET 8 Clean Architecture API<br/>ASP.NET Core • EF Core • JWT RBAC • QuestPDF • Serilog (:5249)"]
    SQL[("MS SQL Server 2022<br/>Stocks • Remnants • Orders • CuttingJobs<br/>StockReservations • StockMovements • Users")]
    SOLVER["Python 3.11 Optimization Engine (FastAPI :8001)<br/>1D OR-Tools CP-SAT • 2D Guillotine (BSSF/BAF) + Kerf + Grain<br/>Independent Geometric Sanity Validator • Fair Baseline KPI"]

    User -->|HTTPS / HTTP| FE
    FE -->|"/api/* (JWT Bearer)"| API
    API -->|EF Core + Atomik İşlemler| SQL
    API -->|"Internal REST (X-Api-Key + Timeout + Retry)"| SOLVER
```

---

## Öne Çıkan Endüstriyel Özellikler

### 1. Optimizasyon Motoru (`/solver-service` — Python / FastAPI)
- **1D Rulo Dilimleme (`POST /api/v1/solve/1d`):** Google OR-Tools CP-SAT ile ana rulo genişliği, sol/sağ zorunlu kenar firesi (*edge trim*), kerf, maksimum bıçak sayısı, fiziksel bıçak yerleşimine göre setup/bıçak değişimi azaltma ve rulo boyu (`required_length_m`) eşleşmesi.
- **2D Levha Giyotin Kesimi (`POST /api/v1/solve/2d`):** Uçtan uca giyotin kesim ağacı (`S0` → alt levha adımları), her gerçek kesimde kerf payı, parça bazlı lif/desen yönü kilidi (`allow_rotation`), birden fazla stratejinin paralel karşılaştırılması ve fiziksel olarak ayrılabilen kullanılabilir artıkların (`remnants`) çıkarılması.
- **Bağımsız Geometrik Doğrulama (Sanity Check) & Adil KPI:** Her plan dönmeden önce bağımsız doğrulayıcıdan geçer; naif (sıralı) plan ile optimize plan yalnızca aynı sipariş kalemleri karşılandığında kıyaslanır (`comparable=false` ise tasarruf alanları boş bırakılır).
- **Toplam Süre Bütçesi:** `max_solve_seconds` bütçesi hazırlık, stratejiler, doğrulama ve naif kıyaslama boyunca tek saat üzerinden uygulanır.

### 2. Kurumsal Backend API (`/backend` — .NET 8 Clean Architecture + MS SQL Server)
- **Katmanlar:** `CutOptima.Domain`, `CutOptima.Application`, `CutOptima.Infrastructure`, `CutOptima.Api`.
- **Güvenlik & RBAC:** JWT Access + atomik tek kullanımlık Refresh Token rotasyonu (`Admin`, `Planner`, `Operator`), RFC 7807 `ProblemDetails`, FluentValidation, Serilog, Swagger/OpenAPI ve `/health`.
- **Üretim İş Akışı & Atomik Stok Yönetimi (`Draft → Approved ⇄ Draft → Executed`):**
  - **Plan Onayı (`POST /api/cutting-jobs/{id}/approve`):** Tek SQL Server işlemi içinde kullanılabilir stoğu koşullu olarak düşer ve `StockReservation` + `StockMovement` oluşturur; eşzamanlı onaylar stoğu asla eksiye düşürmez.
  - **Onay İptali / Stok İadesi (`POST /api/cutting-jobs/{id}/cancel`):** Henüz kesilmemiş (`Approved`) bir planın onayını atomik olarak iptal eder, rezerve edilen stok miktarını kullanılabilir envantere iade eder ve `Released` hareket kaydı yazar (`Executed` işler iptal edilemez — `409 Conflict`).
  - **Operatör Tamamlama (`POST /api/cutting-jobs/{id}/complete`):** Rezervasyonu tüketime çevirir ve kesimde fiziksel olarak oluşan 1D/2D kullanılabilir artıkları kaynak iş ve ana stok izlenebilirliği (`SourceCuttingJobId`, `SourceStockItemId`) ile envantere geri ekler.
  - **Stok Hareket Denetim Uçları:** `GET /api/cutting-jobs/{id}/movements` ve `GET /api/stocks/{id}/movements` ile tüm `Reserved`, `Released`, `Consumed` ve `RemnantCreated` kayıtları izlenebilir.
- **Vektörel Üretim Emri (`GET /api/cutting-jobs/{id}/pdf`):** `QuestPDF` ile çok sayfalı, Türkçe karakter destekli, 1D bıçak konumları + tekrar sayıları ve 2D alt-levha sınırlı giyotin kesim çizimlerini içeren vektörel PDF kesim reçetesi.

### 3. Planlama & Operatör Arayüzü (`/frontend` — React + TypeScript + Tailwind)
- **Rol Bazlı Menü & Ekranlar:** KPI Dashboard (Naif vs. Optimize fire & stok grafikleri), Stok & Artık Yönetimi, Sipariş Oluşturma/Düzenleme, CSV & `.xlsx` Toplu İçe Aktarma (`read-excel-file`, sıfır CVE, saat dilimi kaymasız Excel tarih ayrıştırma), Optimizasyon Çalıştırma, İş Geçmişi ve **Operatör Üretim Ekranı**.
- **Etkileşimli SVG Kesim Haritaları:** Zoom/pan, hover ile sipariş detayı, 1D bıçak konumları & artık blokları, 2D adım adım alt-levha sınırlı giyotin çizgisi.

---

## Rol Yetki Matrisi (RBAC)

| Yetki / Ekran | Admin | Planner | Operator |
|---|:---:|:---:|:---:|
| Malzeme & Makine Profili CRUD | ✅ | Okuma | Okuma |
| Stok, Artık & Sipariş CRUD + CSV/XLSX Yükleme | ✅ | ✅ | Okuma |
| Optimizasyon Çalıştırma (`POST /optimize`) | ✅ | ✅ | ❌ |
| Plan Onayı & İptali (`POST /approve`, `/cancel`) | ✅ | ✅ | ❌ |
| Operatör Tamamlama & Artık Geri Kazanımı (`POST /complete`) | ✅ | ❌ | ✅ |
| Onaylı Üretim Emri PDF İndirme (`GET /pdf`) & Hareket Denetimi | ✅ | ✅ | ✅ |

---

## Hızlı Başlangıç (Tek Komutla Docker Compose)

1. Ortam değişkenleri dosyasını oluşturun ve kendi güçlü parolalarınızı/anahtarlarınızı girin:
   ```bash
   cp .env.example .env
   ```
2. Tüm servisleri (`sqlserver`, `solver-service`, `backend`, `frontend`) tek komutla derleyip başlatın:
   ```bash
   docker compose up --build -d
   ```
3. Servis adresleri:
   - **Web Arayüzü (React + Nginx):** `http://localhost:5173`
   - **Backend API & Swagger:** `http://localhost:5249/swagger` ve `http://localhost:5249/health`
   - **Python Solver:** Container ağı içinde `http://solver-service:8001` (dışa kapalı, `X-Api-Key` korumalı)
4. Durdurmak için:
   ```bash
   docker compose down
   ```

### Production İlk Kurulum (Bootstrap) ve Sağlık Kontrolü (`/health`)
`ASPNETCORE_ENVIRONMENT=Production` modunda uygulama başlangıçta otomatik migration/seed çalıştırmaz. `/health` ucu yalnızca şu üç koşulun tamamı sağlandığında **HTTP 200** döner; aksi halde **HTTP 503** üretir:
1. SQL Server bağlantısı erişilebilir (`database: "connected"`),
2. Tüm EF Core migration’ları uygulanmış (`schemaReady: true`),
3. En az bir aktif `Admin` hesabı oluşturulmuş (`adminInitialized: true`).

Bu sayede yönetici parolası verilmeden çalıştırılan bir bootstrap komutu şemayı uygularsa dahi, ilk yönetici hesabı oluşturulana kadar servis hazır (`200`) görünmez. Aynı veritabanında parola ortam değişkeniyle verilerek komut güvenle yeniden çalıştırılabilir; tekrar çalıştırmalarda ikinci yönetici hesabı oluşmaz ve mevcut parola değişmez. Varsayılan `--bootstrap` demo verisi eklemez.

```bash
# Docker Compose ile (yalnızca şema migration + ilk Admin hesabı; demo verisi eklemez):
docker compose run --rm backend dotnet CutOptima.Api.dll --bootstrap

# Pilot / smoke ortamı için örnek verilerle birlikte:
docker compose run --rm backend dotnet CutOptima.Api.dll --bootstrap --seed-demo

# Yerel .NET CLI ile:
dotnet run --project backend/src/CutOptima.Api -- --bootstrap
```
Kurulum tamamlandığında `/health` **HTTP 200** (`schemaReady: true`, `adminInitialized: true`) döner ve ilk `admin` hesabı giriş yapabilir.

---

## Yerel Geliştirme ve Test Komutları

### Python Solver (`solver-service`)
```bash
cd solver-service
pytest -q
```

### .NET 8 Backend (`backend`)
```bash
cd backend
dotnet test
```
*(Detaylı SQL Server migration, seed ve HTTP istek örnekleri için [backend/README.md](backend/README.md) dosyasına bakın.)*

### React Frontend (`frontend`)
```bash
cd frontend
npm ci
npm run typecheck
npm test
npm run build
```

---

## Örnek Toplu Yükleme Şablonları & CI/CD
- Örnek fabrika CSV şablonları: [docs/templates/sample-stocks-1d-2d.csv](docs/templates/sample-stocks-1d-2d.csv) ve [docs/templates/sample-orders-1d-2d.csv](docs/templates/sample-orders-1d-2d.csv).
- Sürekli Entegrasyon (GitHub Actions): [.github/workflows/ci.yml](.github/workflows/ci.yml) her `push` / `pull_request` üzerinde Python `pytest`, .NET 8 Release build, React `typecheck` + `Vitest` + `vite build` + `npm audit --omit=dev` ve `docker compose config` doğrulamasını çalıştırır.

---

## Doğrulanmış Test Kapsamı
- **Python Optimizasyon Motoru (`pytest`):** 34/34 test geçti (1D bıçak/kerf/setup/rulo boyu, 2D giyotin/kerf/lif yönü/artık, bağımsız doğrulayıcı, 50 ms toplam bütçe regresyonları).
- **.NET 8 Backend (`xUnit` + Gerçek SQL Server + Canlı Solver):** 28/28 test geçti (Migration & idempotent seed, JWT/RBAC, atomik refresh rotasyonu, eşzamanlı stok rezervasyonu, onay iptali & stok iadesi, hareket denetimi, kontrollü rollback, QuestPDF 1D/2D çok sayfalı çıktı).
- **React Frontend (`Vitest` + TypeScript + Vite Build):** 16/16 test geçti, 0 TypeScript hatası, `npm audit --omit=dev` 0 güvenlik açığı.
