# Kurulum

## Windows
1. [Releases](https://github.com/ahmetmum/DbComparer/releases/latest) sayfasından `DbComparer-…-setup.exe` dosyasını indir ve çalıştır.
2. SmartScreen uyarısı çıkarsa **Ek bilgi → Yine de çalıştır**'ı seç; dosya henüz kod imzalı değil.

Yönetici izni ve .NET gerekmez. Dil, Windows dilinden alınır; uygulamadaki workspace menüsünden Türkçe / English arasında geçilir. Uygulama `%LOCALAPPDATA%\Programs\DbComparer` altına kurulur, `.dbcmp` dosyalarını açar. Yeni sürümü eskisinin üzerine kurabilirsin. Kurulumsuz kullanım için zip dosyasını indir.

Toplu kurulum:
```powershell
.\DbComparer-0.1.0-setup.exe /VERYSILENT /CURRENTUSER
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
Uygulama internet istemez; güncelleme denetlemez, veri göndermez. Gereken tek şey, bilgisayardan veritabanı sunucularına ağ erişimidir (varsayılan PostgreSQL 5432, SQL Server 1433). Şirket ağındaki sunucular için VPN gerekebilir. İnternet yalnızca şunlarda gerekir:
- Kurulum dosyasını indirirken
- Veritabanı buluttaysa (Azure SQL, RDS vb.)
- EF projesinin NuGet paketleri bilgisayarda yoksa, ilk derlemede

## Desteklenen veritabanları
| Motor | Hedeflenen sürüm | Otomatik testlerin koştuğu |
|---|---|---|
| PostgreSQL | 12+ | 18 |
| SQL Server / Azure SQL | 2016 SP1+ | LocalDB |

## Veritabanı yetkileri
| İş | PostgreSQL | SQL Server |
|---|---|---|
| Şema karşılaştırma | Bağlanma | `VIEW DEFINITION` |
| Veri karşılaştırma | Tablolarda `SELECT` | Tablolarda `SELECT` |
| Şema aktarma | Nesnelerin sahibi olmak | `db_ddladmin` ya da `db_owner` |
| Veri aktarma | `INSERT`, `UPDATE`, `DELETE`; FK denetimini ertelemek için tablo sahipliği | `INSERT`, `UPDATE`, `DELETE`; FK denetimini ertelemek için `ALTER` |
| Elle değişiklik denetimi | Seçilen prod dışı sunucuda `CREATEDB` | Seçilen prod dışı sunucuda `CREATE DATABASE` |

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
| Saklanan parolalar | `%APPDATA%\DbComparer\secrets.json` (DPAPI ile şifreli) |
| Geri alma dosyaları | `%APPDATA%\DbComparer\backups` |

Kaldırınca `%APPDATA%\DbComparer` yerinde kalır; geri alma dosyalarına ihtiyacın yoksa elle sil. Bu klasörü `DBCOMPARER_HOME` ortam değişkeniyle taşıyabilirsin.
