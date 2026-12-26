# Teknik mimari

.NET 11, Avalonia 12 ve MVVM. Sunucu bileşeni yoktur: uygulama veritabanlarına doğrudan bağlanır, telemetri göndermez.

## Topoloji
```mermaid
flowchart LR
  subgraph pc["Kullanıcının bilgisayarı"]
    app["DbComparer"]
    ws[(".dbcmp workspace<br/>parolasız")]
    home[("%APPDATA%\DbComparer<br/>şifreli parolalar, geri alma dosyaları")]
    ef["dotnet ef<br/>(isteğe bağlı)"]
    src["EF Core projesi"]
    app --- ws
    app --- home
    app --> ef --> src
  end
  subgraph alt["Prod dışı sunucular"]
    dev[(Dev)]
    test[(Test)]
    qa[(QA)]
    tmp[("dbcomparer_shadow_…<br/>geçici")]
  end
  prod[(Prod)]
  llm["Yapay zekâ sunucusu<br/>OpenAI uyumlu, isteğe bağlı"]
  app -->|"5432 / 1433 / 3306 / 1521"| dev & test & qa
  app -->|"kur, oku, sil"| tmp
  app -->|"oku; yazma adla onaylanır"| prod
  app -.->|"şema adları, SQL, hata metni"| llm
```
Bilgisayardan her veritabanına ağ erişimi gerekir (varsayılan PostgreSQL 5432, SQL Server 1433, MySQL 3306, Oracle 1521). Ortamlar birbirine bağlanmaz; veri uygulamanın üzerinden geçer.

Yapay zekâ sunucusuna yalnızca Ayarlar'a adres yazılırsa bağlanılır; veritabanlarıyla o sunucu arasında bağlantı yoktur.

## Bileşenler
```mermaid
flowchart TB
  subgraph App["DbComparer.App"]
    v["Views"] --> vm["ViewModels"]
  end
  subgraph Core["DbComparer.Core"]
    w["Workspaces<br/>dosya, parola"]
    c["Connections<br/>Npgsql, SqlClient, MySqlConnector, Oracle"]
    s["Schema<br/>katalog okuma, karşılaştırma"]
    d["Data<br/>akış halinde karşılaştırma"]
    e["Ef<br/>migration durumu, sapma, uygulama"]
    mig["Migrations<br/>Flyway ve Liquibase geçmişi"]
    dep["Deploy<br/>script üretme, çalıştırma"]
    ai["Ai<br/>isteğe bağlı açıklama ve özet"]
    r["Reports<br/>HTML rapor, zamanlanmış kontrol"]
  end
  vm --> w & s & d & e & mig & dep & r & ai
  r --> w & s
  s & d & e & mig & dep --> c
  e --> s
  ai --> dep
```

| Klasör | Sorumluluk |
|---|---|
| `Schema` | `PgSchemaReader`, `MsSchemaReader`, `MySchemaReader` ve `OraSchemaReader` katalogları ortak modele okur; `Renames` yeniden adlandırmaları tahmin eder; `SchemaComparer` tek tek seçilebilir değişiklikler üretir; `SchemaSnapshot` şemayı dosyada saklar |
| `Data` | Satırları anahtar sırasıyla akıtıp birleştirir; tüm tabloyu belleğe almaz; `DataMask` kaynak değerlerini okunur okunmaz maskeler |
| `Deploy` | Değişiklikleri bağımlılık sırasına dizer, tek transaction'da çalıştırır (MySQL ve Oracle'da yapısal ifadeler transaction dışıdır) |
| `Reports` | Tek dosyalık HTML rapor; Windows Görev Zamanlayıcı ile çalışan kontrol |
| `Ef` | Geçmiş tablosunu okur, `dotnet ef` ile SQL ürettirir, geçici veritabanıyla sapma bulur |
| `Migrations` | Flyway ve Liquibase geçmiş tablolarını kolonlarından tanır, okur ve ortamlar arasında karşılaştırır |
| `Ai` | OpenAI uyumlu sunucuyla konuşur; gönderilecek metinden satır değerlerini ayıklar |
| `Workspaces` | `.dbcmp` dosyası, parola deposu, geri alma klasörü |

## Aktarım akışı
```mermaid
sequenceDiagram
  actor K as Kullanıcı
  participant A as DbComparer
  participant S as Kaynak
  participant H as Hedef
  K->>A: Karşılaştır
  par
    A->>S: Oku
  and
    A->>H: Oku
  end
  A-->>K: Farklar
  K->>A: Seç ve önizle
  A-->>K: SQL ve uyarılar
  K->>A: Uygula (prod: ortam adını yaz)
  A->>A: Geri alma dosyasını kaydet
  A->>H: BEGIN … değişiklikler
  alt Hata ya da beklenmeyen satır sayısı
    A->>H: ROLLBACK
  else Başarılı
    A->>H: COMMIT
  end
```

## Elle değişiklik denetimi
```mermaid
flowchart LR
  h["Ortamın migration geçmişi"] --> l["Uygulanmış migration'lar"]
  p["EF projesi"] --> l
  l --> t["Geçici veritabanını kur"] --> k["Şema karşılaştır"]
  o["Ortamın gerçek şeması"] --> k
  k --> r["Migration'larla açıklanamayan farklar"]
  k --> x["Geçici veritabanını sil"]
```
Bekleyen ve atlanmış migration'lar geçici veritabanına girmez; bu yüzden elle değişiklik gibi görünmezler.

## Tasarım kararları
- **Çeviri:** koddaki Türkçe metin aynı zamanda anahtardır (`L.T`, `L.F`, XAML'de `v:T`); İngilizcesi `en.json` dosyasındadır. Eksik çeviriyi testler yakalar.
- **Şema motoru projenin içinde:** DacFx gibi bir bağımlılık yok; dört motor aynı modeli ve aynı arayüzü kullanır.
- **Değerler kayıpsız metin olarak taşınır:** tarih, ondalık ve ikili veriler sürücü dönüşümünden etkilenmez.
- **Satırlar beklenen eski değerle eşleştirilir:** hedef önizlemeden sonra değiştiyse satır sayısı tutmaz ve işlem geri alınır.
- **Yeniden adlandırma karşılaştırmadan önce uygulanır:** hedef modelin bir kopyasında adlar değiştirilir, kalan farklar bu kopyaya göre çıkar. Script önce adları değiştirir, sonra diğerlerini uygular.
- **MySQL'de tablo başına tek `ALTER TABLE`:** transaction olmadığı için en azından bir tablonun değişikliği ya tümüyle olur ya hiç olmaz.
- **Oracle'da FK'lar kapatılmaz:** kısıtı kapatmak işlemi kesinleştirir. Satırlar bağımlılık sırasıyla yazılır, karşılıklı bakan satırlar sonda bağlanır; böylece veri aktarımı tek işlem kalır.
- **Zamanlanmış kontrol ayrı bir servis değildir:** Görev Zamanlayıcı uygulamayı `--scheduled-check` ile penceresiz açar; iş bitince kapanır.
- **`dotnet ef` çağrıları sıralıdır:** araç, projenin `obj` klasörüne yazdığı için aynı anda iki çağrı çakışır.

## Güvenlik
- Yapay zekâ kapalı gelir. Açılırsa yalnızca yazılan adrese gidilir, yönlendirmeler izlenmez. API anahtarı parolalarla aynı depoda şifreli durur.
- Modele tablo ve kolon adları, yapısal SQL, uyarılar ve hata metni gider; veri aktarımında tablo başına işlem sayısı gider. Hata metnindeki satır değerleri bilinen kalıplara göre ayıklanır, bu yüzden kesin güvence değildir.
- Model yanıtı yalnızca metin olarak gösterilir; hiçbir SQL'i değiştirmez ya da çalıştırmaz.
- Parolalar workspace dosyasına yazılmaz. "Hatırla" seçilirse Windows DPAPI ile, o Windows hesabına özel şifrelenir.
- Maskeleme HMAC-SHA256 kullanır; anahtar kullanıcının klasöründedir. Bu anahtarı ele geçiren, tahmin edebildiği değerleri deneyerek eşleştirebilir; anahtarı paylaşma.
- Prod işareti workspace'tedir ve uygulama tarafında bir önlemdir; gerçek sınırı veritabanı yetkileri koymalıdır.
- EF özellikleri kullanıcının projesini derleyip çalıştırır; yalnızca güvendiğin projeyi seç.

## Yeni veritabanı eklemek
`DbEngine` değeri, bağlantı (`DbConnector`), katalog okuyucu, `SqlDialect`, `SchemaScriptBuilder` ve `Data` içindeki motora özgü SQL ile `tests/` altında bir hedef gerekir.
