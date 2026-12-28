## 0.5.0
- **Connection string'den doldurma:** ortam penceresine yapıştırılan metin sunucu, port, veritabanı, kullanıcı, parola, Windows kimlik doğrulaması ve TLS alanlarını doldurur. PostgreSQL, SQL Server, MySQL/MariaDB ve Oracle'da çalışır; `postgresql://…` ve `mysql://…` adresleri de okunur.
- Yeni logo: ikiye ayrılmış veritabanı silindiri

## 0.4.0
- **Flyway ve Liquibase:** migration geçmişi ortamlar arasında karşılaştırılır; eksik, atlanmış, içeriği farklı ve yarıda kalanlar görünür. Java gerekmez.
- **Ayarlar ekranı:** dil, workspace klasörü ve yapay zekâ
- **İsteğe bağlı yapay zekâ:** OpenAI uyumlu şirket içi bir modelle hata açıklaması ve aktarım özeti. Adres girilmezse hiçbir yere bağlanılmaz.
- **Workspace klasörü:** yeni workspace'ler seçilen klasöre kaydedilir, klasördekiler listelenir

## 0.3.2
- Pencere kapatıldığı boyutta, ekranı kaplıyorsa yine kaplamış olarak açılır
- İlk ekranda ortam akışını gösteren görsel

## 0.3.1
- Zorunlu alan boşken neyin eksik olduğu kutunun altında yazar; "Devam" artık sessiz kalmaz
- Uygulama ikonunun yeni zemini
- Windows 10'da koyu temada küçük pencerelerin başlık çubuğu da koyu

## 0.3.0
- **Oracle** desteği (12.2 ve üstü): şema, veri, paketler, yeniden adlandırma, maskeleme, anlık görüntü. İstemci kurmak gerekmez.
- **Her veritabanının kendi simgesi:** PostgreSQL, SQL Server, MySQL, MariaDB ve Oracle; üst çubukta, ortam listesinde ve akış kartlarında

**Windows 10/11 (x64)** için `DbComparer-…-setup.exe` dosyasını indirip çalıştır. .NET kurman ya da yönetici izni vermen gerekmez. Kurulumsuz kullanmak için zip dosyasını aç ve `DbComparer.exe`'yi çalıştır.

Dosyalar henüz kod imzalı değil; SmartScreen uyarısında **Ek bilgi → Yine de çalıştır** gerekir. İndirdiğin dosyayı `SHA256SUMS.txt` ile doğrulayabilirsin.

[Kurulum](https://github.com/ahmetmum/DbComparer/blob/main/docs/KURULUM.md) · [Kullanım kılavuzu](https://github.com/ahmetmum/DbComparer/blob/main/docs/KULLANIM.md) · [Teknik mimari](https://github.com/ahmetmum/DbComparer/blob/main/docs/MIMARI.md)
