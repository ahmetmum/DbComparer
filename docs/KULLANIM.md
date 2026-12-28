# Kullanım kılavuzu

## 1. Workspace ve ortamlar
**Yeni workspace** ile bir ad ve veritabanı motoru seç. Bir workspace'teki tüm ortamlar aynı motoru kullanır; motorun simgesi üst çubukta ve her ortamın yanında görünür, köşesindeki nokta ortamın rengidir. Soldaki **Ekle** ile bağlantıları gir ve **Bağlantıyı dene** ile kontrol et.

Elinde bir connection string varsa ortam penceresindeki **Connection string'den doldur…** ile yapıştır: sunucu, port, veritabanı, kullanıcı, parola, Windows kimlik doğrulaması ve TLS seçenekleri dolar. .NET biçimi dört motorda da, `postgresql://…` ve `mysql://…` adresleri kendi motorlarında okunur. Metinde olmayan veritabanı ve kullanıcı değişmez; kaydetmeden önce alanları gözden geçir. Diğer seçenekler (zaman aşımı, havuz gibi) alınmaz. `tnsnames.ora` takma adı, SID, birden çok sunucu ve Microsoft Entra ID girişi desteklenmez.

Bilgileri kaydedince ortam keşfedilir: sunucu sürümü, boyut, tablo sayısı, kullanıcı, yetkiler ve EF geçmişinin varlığı okunur. Özet, ortam listesinde ve akış kartında görünür; ayrıntı için üzerine gel. Sonradan yenilemek için ortamın **⋯ → Keşfet** menüsünü kullan. Sunucu sürümleri farklıysa ortam özetinde uyarı çıkar.

Nesne listelerinde ad önündeki renkli etiket türü gösterir: TABLE, VIEW, MVIEW (materialized view), SP (prosedür), FUNC, PKG ve BODY (Oracle paketi ve gövdesi), TRIG, SEQ, TYPE, SCHEMA, ROLE, EXT, GRANT (yetki). Şema adı soluk, nesne adı koyu yazılır.

Ortamlar adlarına göre **dev → test → qa → prod** sırasına dizilir ve renklendirilir. `uat`, `staging` ve `preprod` da qa aşamasına girer. Canlı ortamda **Prod ortamı** kutusunu mutlaka işaretle: yazma onayını adın değil bu kutu açar.

`.dbcmp` dosyasını ekiple paylaşabilirsin; parola içermez, herkes kendi parolasını girer.

### Şema anlık görüntüsü
Bir ortamın **⋯ → Şema anlık görüntüsü al…** menüsü, o anki şemayı `.dbsnap` dosyasına yazar ve salt okunur bir ortam olarak ekler. Yayından önceki hali saklamak ya da bağlanamadığın bir sunucuyla karşılaştırmak için kullan. Başkasının gönderdiği dosyayı **Ekle → Anlık görüntü dosyası…** ile aç.

Dosyada veri ve parola yoktur, ama tablo ve kod tanımları vardır. Anlık görüntüye yazılmaz; hedef seçersen SQL'i yalnızca dosyaya kaydedebilirsin.

## 2. Yön
Üstteki **Kaynak ⇄ Hedef** seçimi her ekranda geçerlidir. Değişiklikler yalnızca hedefe yazılır. Ortadaki düğme yönü ters çevirir.

## 3. Ortam özeti
**Tüm ortamları karşılaştır** kaynağı referans alır. Akıştaki bir ortama tıklayınca onun şema farkları açılır.

![Ortam özeti](img/ozet.png)

- **yok:** kaynakta var, bu ortamda yok
- **yalnızca burada:** bu ortamda var, kaynakta yok
- **n fark:** iki tarafta da var, tanımı farklı

### HTML rapor
**Rapor…** düğmesi farkları tek bir HTML dosyasına yazar; internetsiz açılır, e-postayla gönderilebilir. Ortam özeti ve şema raporunda tanımların tamamı, veri raporunda yalnızca satır sayıları bulunur.

### Zamanlanmış kontrol
**Zamanla…** ile bu karşılaştırmayı her gün ya da birkaç saatte bir kendiliğinden çalıştırırsın. Seçili kaynak referans alınır, hiçbir ortama yazılmaz.
- Rapor `%APPDATA%\DbComparer\reports` klasörüne yazılır, son 30'u saklanır.
- Sonuç bir öncekinden farklıysa küçük bir pencere açılır; aynıysa hiçbir şey görünmez.
- Ortamların parolası **hatırla** ile kaydedilmiş olmalı ve Windows oturumun açık olmalı.
- Uygulamayı ya da workspace dosyasını taşırsan yeniden zamanla. Uygulamayı kaldırmadan önce **Zamanlamayı kaldır**.

## 4. Şema farkları
![Şema](img/sema.png)

Soldan nesneleri, sağ üstten tek tek değişiklikleri seç. Veri kaybettirebilecek silmeler, roller ve yetkiler seçili gelmez; bilerek işaretlemen gerekir. ⚠ işareti uyarı olduğunu gösterir.

### Yeniden adlandırma
Adı değişen tablo ve kolonlar "sil + ekle" yerine **Yeniden adlandır** olarak gösterilir, içindeki veri korunur. Bu bir tahmindir: aynı tip ve benzer ad aranır (`adress → address`, `CustomerName → customer_name`). Adı hiç benzemeyenler ekle + sil görünür.

İkisi aslında ayrı kolonlarsa **Yeniden adlandırma değil**'e bas; karar workspace'e kaydedilir. View, fonksiyon ve prosedür metinlerindeki eski adlar kendiliğinden değişmez, onları kaynaktaki halleriyle aktar.

## 5. Veri farkları
![Veri](img/veri.png)

Lookup, parametre ve ayar tabloları içindir. Tabloları işaretleyip **Seçilileri karşılaştır**'a bas. Tablo başına şunları ayarlayabilirsin:

- **Eşleştirme anahtarı:** varsayılan, birincil anahtardır. Ortamlar arasında kimlikler farklıysa `code` gibi doğal bir anahtar yaz.
- **Yok sayılan kolonlar:** ör. `updated_at`
- **WHERE filtresi:** iki tarafa da uygulanır
- **Maskeleme:** kişisel veriyi sahte değerle değiştirir

### Maskeleme
Prod verisini dev ya da test ortamına taşırken kullan. `eposta: email, ad: name` biçiminde yaz ya da **Öner** ile kolon adlarından tahmin ettir.

| Tür | Sonuç |
|---|---|
| `email` | `u5eb8dcd317bbe44d@example.com` |
| `name` | Uydurma ad, soyad |
| `digits` | Rakamlar değişir, biçim kalır: `0532 111 22 33` → `2227 904 26 81` |
| `text` | 16 karakterlik anlamsız metin |
| `null` | Boş bırakır; metin olmayan kolonlarda tek seçenek |

- Değerler kaynaktan okunurken değişir; gerçek değer ekrana, SQL'e ve dosyaya girmez.
- Aynı değer her tabloda aynı sonucu verir. Bunu sağlayan anahtar bilgisayarında kalır; başka bilgisayarda sonuç farklıdır.
- Hedef prod ise maskeli kolonlar hiç yazılmaz.
- **Öner** kolon adına bakar, her şeyi yakalayamaz. Serbest metin ve JSON alanlarını kendin kontrol et.

Silinecek satırlar seçili gelmez.

## 6. Önizleme ve uygulama
![Önizleme](img/onizleme.png)

**SQL'i önizle…** çalışacak SQL'i ve uyarıları gösterir. Buradan `.sql` olarak kaydedebilir ya da uygulayabilirsin. Prod hedefte ortam adını elle yazman gerekir.

Uygulamadan önce geri alma dosyası kaydedilir. İşlem tek transaction'dır; hata olursa tümü geri alınır. Tek istisna, PostgreSQL enum'larına eklenen değerlerdir: onlar önce ve ayrı kaydedilir.

**MySQL, MariaDB ve Oracle farklıdır:** bu sunucular yapısal değişiklikleri geri alamaz. Şema aktarımı ortada hata verirse önceki ifadeler kalır; uygulama kaçının uygulandığını söyler ve geri alma dosyasını yine hazırlar. Veri aktarımı orada da tek işlemdir.

> Şema geri alma dosyası yapıyı geri getirir, silinen veriyi getirmez. Veri geri alma dosyası gerçek satırları içerir; paylaşırken dikkat et. Prod'a aktarmadan önce veritabanının yedeğini al.

## 7. Migration
**Durumu kontrol et**, her ortamın migration geçmişini okuyup yan yana gösterir. EF Core, Flyway ve Liquibase kendiliğinden tanınır; Java kurmak gerekmez.

| Araç | Okunan tablo | Neleri gösterir |
|---|---|---|
| EF Core | `__EFMigrationsHistory` | Bekleyen, atlanmış, kodda olmayan |
| Flyway | `flyway_schema_history` | Eksik, atlanmış, içeriği farklı, hatalı |
| Liquibase | `DATABASECHANGELOG` | Eksik, içeriği farklı |

- Flyway ve Liquibase tabloları kolonlarından tanınır; adını değiştirdiysen de bulunur.
- **farklı:** aynı migration'ın sağlaması ortamlar arasında tutmuyor; uygulandıktan sonra değiştirilmiş olabilir.
- **baseline:** Flyway devreye girmeden önce var olan kısım; eksik sayılmaz.
- **mark_ran:** Liquibase bu changeset'i çalıştırmadan uygulanmış saymış.
- Karşılaştırma yalnızca veritabanları arasındadır; Java projesindeki dosyalar okunmaz. Hiçbir ortamda çalışmamış migration görünmez.
- Flyway ve Liquibase'de bekleyenleri uygulama kendi araçlarına bırakılmıştır.

### EF Core
Migration'ların bulunduğu proje klasörünü seç. API ya da Web projen ayrıysa başlangıç projesini, birden çok context varsa DbContext adını da gir.

| Düğme | Ne yapar | Projeyi derler mi |
|---|---|---|
| **Durumu kontrol et** | Hangi migration hangi ortamda uygulanmış, gösterir | Hayır |
| **Bekleyenleri uygula** | EF'in ürettiği SQL'i önizleyip hedefe uygular | Evet |
| **Elle değişiklikleri ara** | Migration'lardan gelmeyen farkları bulur | Evet |

"Elle değişiklikleri ara", ortama uygulanmış migration'lardan geçici bir veritabanı kurar, karşılaştırır ve siler. Prod sunucusunda geçici veritabanı açılmaz.

`CREATE INDEX CONCURRENTLY` gibi transaction içinde çalışamayan migration'ları `dotnet ef` ile uygula.

## 8. Ayarlar ve yapay zekâ
Sağ alttaki **Ayarlar** düğmesinden dili, workspace klasörünü ve isteğe bağlı yapay zekâ sunucusunu ayarlarsın.

### Workspace klasörü
Bir klasör seçersen yeni workspace'ler sorulmadan oraya kaydedilir, **Dosya aç** orada başlar ve klasördeki workspace'ler (üç alt klasöre kadar) ilk ekranda ve sol üst menüde listelenir. Ortak bir ağ klasörü de olur. Var olan dosyalar taşınmaz; istersen kendin taşı, klasörde görünürler.

### Yapay zekâ
Şirket içindeki vLLM, Ollama, LM Studio ya da LiteLLM gibi OpenAI uyumlu her sunucu olur.

1. **Adres:** ör. `http://llm-sunucu:8000/v1`. Yalnızca sunucuyu yazarsan `/v1` eklenir.
2. **API anahtarı:** sunucu istemiyorsa boş bırak. Windows'ta şifreli saklanır; macOS ve Linux'ta uygulama kapanınca unutulur.
3. **Bağlantıyı dene**'ye bas, listeden modeli seç ve kaydet.

Ayarlıyken iki yerde devreye girer:
- **Hata penceresi ve bağlantı denemesi:** olası neden ve çözüm adımları.
- **Önizleme:** yapılacak işin özeti; neyin değişeceği ve neye dikkat edileceği.

![Yapılacak işin özeti](img/ai-ozet.png)

Metin modelin yorumudur ve hatalı olabilir; karar için SQL'e ve uyarılara bak. Sunucu yanıt vermezse uygulama aynen çalışır.

**Ne gönderilir:** tablo ve kolon adları, yapısal SQL (fonksiyon ve prosedür gövdeleri dahil), uyarılar ve hata metni. Veri aktarımında yalnızca hangi tabloda kaç ekleme, güncelleme ve silme olduğu gider. Hata metnindeki satır değerleri bilinen kalıplara göre ayıklanır; alışılmadık bir hatada kaçabilir, hassas veride şirket içi bir sunucu kullan. Parolalar gönderilmez.

Yapay zekâyı kapatmak için adresi boşalt; kayıtlı anahtar da silinir.

## Otomatik aktarılmayanlar
- **Gösterilir, elle yapılır:** SQL Server'da identity ekleme/kaldırma, temporal, bellek içi ve bölümlenmiş tablolar; PostgreSQL'de enum'dan değer silme, domain/composite tip ve bölümleme değişikliği.
- **Uyarı olarak listelenir:** RLS politikaları, aggregate'ler, CLR ve şifreli modüller, XML/spatial index'ler.
- **Karşılaştırılmaz:** açıklamalar (MySQL kolon açıklamaları hariç), nesne sahipliği, synonym.
- **MySQL / MariaDB:** kullanıcı yetkileri, event'ler, tablo motoru ve bölümlenmiş tablolar aktarılmaz. View ve prosedürlerin DEFINER bilgisi taşınmaz; aktaran kullanıcı sahip olur.
- **Oracle:** tek şema karşılaştırılır; ortam bilgilerindeki **Şema** boşsa kullanıcının kendi şemasıdır. Şema adı ortamlar arasında farklı olabilir. Yetkiler, synonym'ler, tablespace ve depolama ayarları aktarılmaz; bölümlenmiş, IOT, cluster ve external tablolar yalnızca uyarı olarak görünür.
- **Oracle'da kolon tipi:** dolu kolonun tipi değişiyor ya da daralıyorsa veri yeni kolona kopyalanır ve kolon tablonun sonuna geçer; önizlemede uyarı çıkar.
- **Oracle'da `GENERATED ALWAYS` identity:** bu tablolara satır eklenemez; önce kolonu `BY DEFAULT` yap.

## Sık karşılaşılan durumlar
| Durum | Çözüm |
|---|---|
| "dotnet ef aracı kurulu değil" | `dotnet tool install --global dotnet-ef` |
| "Hedefin migration geçmişi önizlemeden sonra değişmiş" | Başka biri migration uygulamış; yeniden dene |
| Geçici veritabanı açılamadı | Seçilen sunucuda CREATE DATABASE yetkisi iste ya da başka sunucu seç |
| Yapay zekâ: "HTTP 401" | API anahtarını kontrol et |
| Yapay zekâ: "HTTP 404" ya da "Yanıt OpenAI biçiminde değil" | Adres genellikle `/v1` ile biter; model adını da **Bağlantıyı dene** listesinden seç |
| Yapay zekâ: "zamanında yanıt vermedi" | Model üç dakikada bitiremedi; daha küçük ya da hızlı bir model seç |
| Sertifika hatası | Sunucuya güvenilir sertifika kur; yalnızca iç ağda "Sunucu sertifikasını doğrulama" seçeneğini kullan |
