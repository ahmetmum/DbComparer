# <img src="docs/img/logo.svg" width="36" alt=""> DbComparer

Bir uygulamanın **dev → test → qa → prod** veritabanlarını karşılaştıran masaüstü uygulaması. Şema ve veri farklarını gösterir; seçtiklerini önizleme ve onaydan sonra istediğin yönde aktarır. PostgreSQL, SQL Server, MySQL, MariaDB ve Oracle destekler.

<img src="docs/img/db-postgresql.svg" width="28" alt="PostgreSQL"> <img src="docs/img/db-sqlserver.svg" width="28" alt="SQL Server"> <img src="docs/img/db-mysql.svg" width="28" alt="MySQL"> <img src="docs/img/db-mariadb.svg" width="28" alt="MariaDB"> <img src="docs/img/db-oracle.svg" width="28" alt="Oracle">

![Ortam akışı](docs/img/akis.png)

**[Son sürümü indir](https://github.com/ahmetmum/DbComparer/releases/latest)** (Windows 10/11 x64; kurulumlu ya da kurulumsuz zip)

| Doküman | İçerik |
|---|---|
| [Kurulum](docs/KURULUM.md) | Setup, kaynak koddan çalıştırma, gereken veritabanı yetkileri |
| [Kullanım kılavuzu](docs/KULLANIM.md) | Workspace, şema, veri ve migration ekranları |
| [Teknik mimari](docs/MIMARI.md) | Bileşenler, topoloji, aktarım akışı, güvenlik |

Aynı dokümanlar HTML olarak [docs/html](docs/html) klasöründe ve kurulumun içinde bulunur.

## Neler yapar
- **Ortam özeti:** tüm ortamların kaynağa göre durumu tek ekranda.
- **Şema aktarımı:** tablo, index, kısıt, view, fonksiyon, prosedür, trigger, sequence, tip, Oracle paketi, rol ve yetkiler.
- **Veri aktarımı:** seçilen tablolarda satır satır fark; ekleme, güncelleme, silme.
- **Yeniden adlandırmayı tanır:** adı değişen kolon silinip eklenmez, veri korunur.
- **Maskeleme:** prod'dan dev'e taşırken e-posta, ad, telefon gibi alanlar sahte değerle değişir.
- **Şema anlık görüntüsü:** şemayı dosyaya alıp sonradan ya da bağlantısız karşılaştırma.
- **HTML rapor ve zamanlanmış kontrol:** farklar değişince haber verir.
- **Flyway ve Liquibase:** geçmiş tablolarını ortamlar arasında karşılaştırma; eksik, atlanmış, içeriği farklı ve yarıda kalan migration'lar.
- **EF Core:** hangi migration nerede uygulanmış, bekleyenleri uygulama, elle yapılmış değişiklikleri bulma.
- **İsteğe bağlı yapay zekâ:** OpenAI uyumlu şirket içi bir modelle hata açıklaması ve aktarım özeti.
- **Ortam keşfi:** bağlantıyı girince sunucu sürümü, boyut ve yetkiler okunur; farklı sürümler için uyarır.
- **Türkçe ve İngilizce arayüz.** Çalışmak için internet gerekmez, veritabanlarına ağ erişimi yeter.
- **Güvenli yazma:** SQL önizlemesi, tek transaction, geri alma dosyası, prod için adla onay.

![Şema farkları](docs/img/sema.png)

## Geliştirme
```powershell
dotnet run --project src/DbComparer.App
tests\run-tests.ps1                                  # motorlar
tests\run-tests.ps1 -Project DbComparer.UiTests      # arayüz, görünmez pencerede
```
Testler geçici bir PostgreSQL kümesi ve LocalDB örneği açıp siler; var olan veritabanlarına dokunmaz. EF testleri `dotnet-ef` aracını kullanır. MySQL, MariaDB ve Oracle testleri her gönderimde GitHub Actions'ta gerçek sunucularla koşar.

Dokümanlar değişince HTML'lerini `docs\build.ps1` üretir.

Yeni sürüm: `git tag v0.4.0` ve `git push origin v0.4.0`. GitHub Actions kurulum dosyasını üretir, kurup açarak dener ve Releases'a koyar.

## Lisans
[MIT](LICENSE). Veritabanı simgeleri bu uygulama için çizildi, üreticilerin logoları değildir; adlar ve markalar sahiplerine aittir. Oracle sürücüsü (`Oracle.ManagedDataAccess.Core`) kendi lisansıyla dağıtılır; metni kurulumdaki `licenses` klasöründedir.
