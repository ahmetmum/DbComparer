# DbComparer

Bir uygulamanın **dev → test → qa → prod** veritabanlarını karşılaştıran masaüstü uygulaması. Şema ve veri farklarını gösterir; seçtiklerini önizleme ve onaydan sonra istediğin yönde aktarır. PostgreSQL ve SQL Server destekler.

![Ortam akışı](docs/img/akis.png)

**[Son sürümü indir](https://github.com/ahmetmum/DbComparer/releases/latest)** (Windows 10/11 x64)

| Doküman | İçerik |
|---|---|
| [Kurulum](docs/KURULUM.md) | Setup, kaynak koddan çalıştırma, gereken veritabanı yetkileri |
| [Kullanım kılavuzu](docs/KULLANIM.md) | Workspace, şema, veri ve EF migration ekranları |
| [Teknik mimari](docs/MIMARI.md) | Bileşenler, topoloji, aktarım akışı, güvenlik |

## Neler yapar
- **Ortam özeti:** tüm ortamların kaynağa göre durumu tek ekranda.
- **Şema aktarımı:** tablo, index, kısıt, view, fonksiyon, prosedür, trigger, sequence, tip, rol ve yetkiler.
- **Veri aktarımı:** seçilen tablolarda satır satır fark; ekleme, güncelleme, silme.
- **EF Core:** hangi migration nerede uygulanmış, bekleyenleri uygulama, elle yapılmış değişiklikleri bulma.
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
Testler geçici bir PostgreSQL kümesi ve LocalDB örneği açıp siler; var olan veritabanlarına dokunmaz. EF testleri `dotnet-ef` aracını kullanır.

Yeni sürüm: `git tag v0.2.0` ve `git push origin v0.2.0`. GitHub Actions kurulum dosyasını üretir, kurup açarak dener ve Releases'a koyar.

## Lisans
[MIT](LICENSE)
