# Kullanım kılavuzu

## 1. Workspace ve ortamlar
**Yeni workspace** ile bir ad ve veritabanı motoru seç. Bir workspace'teki tüm ortamlar aynı motoru kullanır. Soldaki **Ekle** ile bağlantıları gir ve **Bağlantıyı dene** ile kontrol et.

Bilgileri kaydedince ortam keşfedilir: sunucu sürümü, boyut, tablo sayısı, kullanıcı, yetkiler ve EF geçmişinin varlığı okunur. Özet, ortam listesinde ve akış kartında görünür; ayrıntı için üzerine gel. Sonradan yenilemek için ortamın **⋯ → Keşfet** menüsünü kullan. Sunucu sürümleri farklıysa ortam özetinde uyarı çıkar.

Nesne listelerinde ad önündeki renkli etiket türü gösterir: TABLE, VIEW, MVIEW (materialized view), SP (prosedür), FUNC, TRIG, SEQ, TYPE, SCHEMA, ROLE, EXT, GRANT (yetki). Şema adı soluk, nesne adı koyu yazılır.

Ortamlar adlarına göre **dev → test → qa → prod** sırasına dizilir ve renklendirilir. `uat`, `staging` ve `preprod` da qa aşamasına girer. Canlı ortamda **Prod ortamı** kutusunu mutlaka işaretle: yazma onayını adın değil bu kutu açar.

`.dbcmp` dosyasını ekiple paylaşabilirsin; parola içermez, herkes kendi parolasını girer.

## 2. Yön
Üstteki **Kaynak ⇄ Hedef** seçimi her ekranda geçerlidir. Değişiklikler yalnızca hedefe yazılır. Ortadaki düğme yönü ters çevirir.

## 3. Ortam özeti
**Tüm ortamları karşılaştır** kaynağı referans alır. Akıştaki bir ortama tıklayınca onun şema farkları açılır.

![Ortam özeti](img/ozet.png)

- **yok:** kaynakta var, bu ortamda yok
- **yalnızca burada:** bu ortamda var, kaynakta yok
- **n fark:** iki tarafta da var, tanımı farklı

## 4. Şema farkları
![Şema](img/sema.png)

Soldan nesneleri, sağ üstten tek tek değişiklikleri seç. Veri kaybettirebilecek silmeler, roller ve yetkiler seçili gelmez; bilerek işaretlemen gerekir. ⚠ işareti uyarı olduğunu gösterir.

## 5. Veri farkları
![Veri](img/veri.png)

Lookup, parametre ve ayar tabloları içindir. Tabloları işaretleyip **Seçilileri karşılaştır**'a bas. Tablo başına şunları ayarlayabilirsin:

- **Eşleştirme anahtarı:** varsayılan, birincil anahtardır. Ortamlar arasında kimlikler farklıysa `code` gibi doğal bir anahtar yaz.
- **Yok sayılan kolonlar:** ör. `updated_at`
- **WHERE filtresi:** iki tarafa da uygulanır

Silinecek satırlar seçili gelmez.

## 6. Önizleme ve uygulama
![Önizleme](img/onizleme.png)

**SQL'i önizle…** çalışacak SQL'i ve uyarıları gösterir. Buradan `.sql` olarak kaydedebilir ya da uygulayabilirsin. Prod hedefte ortam adını elle yazman gerekir.

Uygulamadan önce geri alma dosyası kaydedilir. İşlem tek transaction'dır; hata olursa tümü geri alınır. Tek istisna, PostgreSQL enum'larına eklenen değerlerdir: onlar önce ve ayrı kaydedilir.

> Şema geri alma dosyası yapıyı geri getirir, silinen veriyi getirmez. Veri geri alma dosyası gerçek satırları içerir; paylaşırken dikkat et. Prod'a aktarmadan önce veritabanının yedeğini al.

## 7. EF migration
Migration'ların bulunduğu proje klasörünü seç. API ya da Web projen ayrıysa başlangıç projesini, birden çok context varsa DbContext adını da gir.

| Düğme | Ne yapar | Projeyi derler mi |
|---|---|---|
| **Durumu kontrol et** | Hangi migration hangi ortamda uygulanmış, gösterir | Hayır |
| **Bekleyenleri uygula** | EF'in ürettiği SQL'i önizleyip hedefe uygular | Evet |
| **Elle değişiklikleri ara** | Migration'lardan gelmeyen farkları bulur | Evet |

"Elle değişiklikleri ara", ortama uygulanmış migration'lardan geçici bir veritabanı kurar, karşılaştırır ve siler. Prod sunucusunda geçici veritabanı açılmaz.

`CREATE INDEX CONCURRENTLY` gibi transaction içinde çalışamayan migration'ları `dotnet ef` ile uygula.

## Otomatik aktarılmayanlar
- **Gösterilir, elle yapılır:** SQL Server'da identity ekleme/kaldırma, temporal, bellek içi ve bölümlenmiş tablolar; PostgreSQL'de enum'dan değer silme, domain/composite tip ve bölümleme değişikliği.
- **Uyarı olarak listelenir:** RLS politikaları, aggregate'ler, CLR ve şifreli modüller, XML/spatial index'ler.
- **Karşılaştırılmaz:** açıklamalar, nesne sahipliği, synonym.
- **Yeniden adlandırma** "ekle + sil" görünür.

## Sık karşılaşılan durumlar
| Durum | Çözüm |
|---|---|
| "dotnet ef aracı kurulu değil" | `dotnet tool install --global dotnet-ef` |
| "Hedefin migration geçmişi önizlemeden sonra değişmiş" | Başka biri migration uygulamış; yeniden dene |
| Geçici veritabanı açılamadı | Seçilen sunucuda CREATE DATABASE yetkisi iste ya da başka sunucu seç |
| Sertifika hatası | Sunucuya güvenilir sertifika kur; yalnızca iç ağda "Sunucu sertifikasını doğrulama" seçeneğini kullan |
