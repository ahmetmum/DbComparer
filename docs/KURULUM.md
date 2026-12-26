# Kurulum

## Windows
1. [Releases](https://github.com/ahmetmum/DbComparer/releases/latest) sayfasından `DbComparer-…-setup.exe` dosyasını indir ve çalıştır.
2. SmartScreen uyarısı çıkarsa **Ek bilgi → Yine de çalıştır**'ı seç; dosya henüz kod imzalı değil.

Yönetici izni ve .NET gerekmez. Dil, Windows dilinden alınır; uygulamadaki workspace menüsünden Türkçe / English arasında geçilir. Uygulama `%LOCALAPPDATA%\Programs\DbComparer` altına kurulur, `.dbcmp` dosyalarını açar. Yeni sürümü eskisinin üzerine kurabilirsin. Kurulumsuz (portable) kullanım için `DbComparer-…-win-x64.zip` dosyasını indir, bir klasöre aç ve `DbComparer.exe`'yi çalıştır; ayarlar yine aşağıdaki klasörde tutulur.

Toplu kurulum:
```powershell
.\DbComparer-0.3.2-setup.exe /VERYSILENT /CURRENTUSER
```

## macOS ve Linux
Hazır paket yok; bu sistemlerde henüz denenmedi. .NET 11 SDK ile kaynak koddan çalıştırılabilir:
```bash
git clone https://github.com/ahmetmum/DbComparer.git
cd DbComparer
dotnet run --project src/DbComparer.App
```
Windows dışında parola kalıcı saklanmaz, her oturumda sorulur.

## Ağ ve internet
Uygulama internet istemez; güncelleme denetlemez, veri göndermez. Tek istisna, Ayarlar'a kendin bir yapay zekâ adresi yazmandır; o zaman yalnızca o adrese bağlanır. Gereken tek şey, bilgisayardan veritabanı sunucularına ağ erişimidir (varsayılan PostgreSQL 5432, SQL Server 1433, MySQL 3306, Oracle 1521). Şirket ağındaki sunucular için VPN gerekebilir. İnternet yalnızca şunlarda gerekir:
- Kurulum dosyasını indirirken
- Veritabanı buluttaysa (Azure SQL, RDS vb.)
- EF projesinin NuGet paketleri bilgisayarda yoksa, ilk derlemede

## Desteklenen veritabanları
| Motor | Hedeflenen sürüm | Otomatik testlerin koştuğu |
|---|---|---|
| PostgreSQL | 12+ | 18 |
| SQL Server / Azure SQL | 2016 SP1+ | LocalDB |
| MySQL | 8.0+ | 8.0, 8.4 |
| MariaDB | 10.5+ | 10.11, 11.4 |
| Oracle | 12.2+ | 18c, 21c, 23ai |

MySQL, MariaDB ve Oracle'da EF migration uygulama gerçek bir EF projesiyle henüz denenmedi; MySQL / MariaDB'de elle değişiklik denetimi de öyle. Oracle'da elle değişiklik denetimi yoktur.

Oracle için istemci (Instant Client) kurman gerekmez. Ortam eklerken veritabanı yerine **servis adını** (ör. `ORCLPDB1`) yaz; SID ve `tnsnames.ora` desteklenmez.

## Veritabanı yetkileri
| İş | PostgreSQL | SQL Server | MySQL / MariaDB | Oracle |
|---|---|---|---|---|
| Şema karşılaştırma | Bağlanma | `VIEW DEFINITION` | `SELECT`, `SHOW VIEW`, `TRIGGER`; prosedür metinleri için `SHOW_ROUTINE` | Şemanın sahibi olarak bağlanmak; başka şema için `SELECT_CATALOG_ROLE` ve `SELECT ANY TABLE` |
| Veri karşılaştırma | Tablolarda `SELECT` | Tablolarda `SELECT` | Tablolarda `SELECT` | Tablolarda `SELECT` |
| Şema aktarma | Nesnelerin sahibi olmak | `db_ddladmin` ya da `db_owner` | Veritabanında `ALL PRIVILEGES` | Kendi şemasında `CREATE TABLE`, `VIEW`, `PROCEDURE`, `TRIGGER`, `SEQUENCE`, `TYPE`, `MATERIALIZED VIEW` |
| Veri aktarma | `INSERT`, `UPDATE`, `DELETE`; FK denetimini ertelemek için tablo sahipliği | `INSERT`, `UPDATE`, `DELETE`; FK denetimini ertelemek için `ALTER` | `INSERT`, `UPDATE`, `DELETE` | `INSERT`, `UPDATE`, `DELETE`; identity sayacını ilerletmek için `ALTER` |
| Elle değişiklik denetimi | Seçilen prod dışı sunucuda `CREATEDB` | Seçilen prod dışı sunucuda `CREATE DATABASE` | Seçilen prod dışı sunucuda `CREATE`, `DROP` | – |

Prod için yalnızca okuyabilen bir hesap tanımlaman önerilir; aktarımı `.sql` dosyası olarak alıp yetkili kişi çalıştırabilir.

## EF Core özellikleri için
"Migration durumu" ek araç istemez. Bekleyenleri uygulama ve elle değişiklik denetimi .NET SDK ve `dotnet-ef` ister:
```powershell
dotnet tool install --global dotnet-ef
```

## Dosyaların yeri
| Ne | Nerede |
|---|---|
| Workspace | Senin seçtiğin klasördeki `.dbcmp` dosyası |
| Dil, son açılanlar, pencere boyutu, workspace klasörü | `%APPDATA%\DbComparer` |
| Yapay zekâ adresi ve modeli | `%APPDATA%\DbComparer\ai.json` (anahtar parolalarla birlikte şifreli) |
| Saklanan parolalar | `%APPDATA%\DbComparer\secrets.json` (DPAPI ile şifreli) |
| Geri alma dosyaları | `%APPDATA%\DbComparer\backups` |
| Zamanlanmış kontrol raporları | `%APPDATA%\DbComparer\reports` |
| Maskeleme anahtarı | `%APPDATA%\DbComparer\mask.key` |
| Bu kılavuzun HTML hali | Kurulum klasöründe `docs` |

Kaldırınca `%APPDATA%\DbComparer` yerinde kalır; geri alma dosyalarına ihtiyacın yoksa elle sil. Bu klasörü `DBCOMPARER_HOME` ortam değişkeniyle taşıyabilirsin.
