#pragma once

#include <windows.h>

namespace audiopilot::launcher {

// Errors can occur before any managed resources or user settings are available.
struct LauncherMessages {
    const char* heading;
    const char* busy;
    const char* invalid;
    const char* denied;
    const char* failed;
    const char* elevated;
    const char* missing;
    const char* unreadable;
};

inline constexpr LauncherMessages kEnglish {
    "AudioPilot could not start.",
    "Another AudioPilot launch or update is in progress. Wait for it to finish, then try again.",
    "AudioPilot files or update state are missing or invalid. Reopen AudioPilot to recover, or extract or reinstall a complete copy.",
    "AudioPilot could not access its files. Check the folder permissions, then try again.",
    "AudioPilot could not finish starting. Try again. If this continues, extract or reinstall a complete copy.",
    "Open AudioPilot without administrator privileges to use the portable launcher.",
    "AudioPilot files are missing. Extract or reinstall a complete copy.",
    "AudioPilot files or update state could not be read. Close AudioPilot and reopen it to recover. If this continues, extract or reinstall a complete copy."
};

#ifndef CLI_LAUNCHER
inline constexpr LauncherMessages kArabic {
    "تعذّر بدء تشغيل AudioPilot.",
    "يجري تشغيل AudioPilot أو تحديثه. انتظر حتى تنتهي العملية ثم أعد المحاولة.",
    "ملفات AudioPilot أو بيانات التحديث مفقودة أو غير صالحة. أعد فتح AudioPilot لاستعادتها، أو استخرج نسخة كاملة أو أعد تثبيتها.",
    "تعذّر على AudioPilot الوصول إلى ملفاته. تحقّق من أذونات المجلد ثم أعد المحاولة.",
    "تعذّر إكمال تشغيل AudioPilot. أعد المحاولة. إذا استمرت المشكلة، فاستخرج نسخة كاملة أو أعد تثبيتها.",
    "افتح AudioPilot دون صلاحيات المسؤول لاستخدام مشغّل النسخة المحمولة.",
    "بعض ملفات AudioPilot مفقودة. استخرج نسخة كاملة أو أعد تثبيتها.",
    "تعذّرت قراءة ملفات AudioPilot أو بيانات التحديث. أغلق AudioPilot وأعد فتحه لاستعادتها. إذا استمرت المشكلة، فاستخرج نسخة كاملة أو أعد تثبيتها."
};

inline constexpr LauncherMessages kItalian {
    "Impossibile avviare AudioPilot.",
    "È già in corso un avvio o un aggiornamento di AudioPilot. Attendi il completamento e riprova.",
    "I file di AudioPilot o i dati dell'aggiornamento sono mancanti o non validi. Riapri AudioPilot per ripristinarli oppure estrai o reinstalla una copia completa.",
    "AudioPilot non può accedere ai propri file. Controlla le autorizzazioni della cartella e riprova.",
    "Impossibile completare l'avvio di AudioPilot. Riprova. Se il problema persiste, estrai o reinstalla una copia completa.",
    "Apri AudioPilot senza privilegi di amministratore per usare la versione portatile.",
    "Mancano alcuni file di AudioPilot. Estrai o reinstalla una copia completa.",
    "Impossibile leggere i file di AudioPilot o i dati dell'aggiornamento. Chiudi e riapri AudioPilot per ripristinarli. Se il problema persiste, estrai o reinstalla una copia completa."
};

inline constexpr LauncherMessages kKorean {
    "AudioPilot을 시작할 수 없습니다.",
    "AudioPilot을 시작하거나 업데이트하는 중입니다. 완료된 후 다시 시도하세요.",
    "AudioPilot 파일 또는 업데이트 상태 정보가 없거나 올바르지 않습니다. 복구하려면 AudioPilot을 다시 열거나 전체 패키지의 압축을 풀거나 다시 설치하세요.",
    "AudioPilot에서 파일에 액세스할 수 없습니다. 폴더 권한을 확인한 후 다시 시도하세요.",
    "AudioPilot을 시작하지 못했습니다. 다시 시도하세요. 문제가 계속되면 전체 패키지의 압축을 풀거나 다시 설치하세요.",
    "포터블 실행기를 사용하려면 관리자 권한 없이 AudioPilot을 여세요.",
    "AudioPilot 파일이 없습니다. 전체 패키지의 압축을 풀거나 다시 설치하세요.",
    "AudioPilot 파일 또는 업데이트 상태 정보를 읽을 수 없습니다. 복구하려면 AudioPilot을 닫았다가 다시 여세요. 문제가 계속되면 전체 패키지의 압축을 풀거나 다시 설치하세요."
};

inline constexpr LauncherMessages kTurkish {
    "AudioPilot başlatılamadı.",
    "AudioPilot şu anda başlatılıyor veya güncelleniyor. İşlem tamamlanınca yeniden deneyin.",
    "AudioPilot dosyaları veya güncelleme durumu eksik ya da geçersiz. Kurtarma için AudioPilot'u yeniden açın veya tam paketi arşivden çıkarın ya da yeniden yükleyin.",
    "AudioPilot dosyalarına erişemedi. Klasör izinlerini kontrol edip yeniden deneyin.",
    "AudioPilot başlatılamadı. Yeniden deneyin. Sorun sürerse tam paketi arşivden çıkarın veya yeniden yükleyin.",
    "Taşınabilir başlatıcıyı kullanmak için AudioPilot'u yönetici ayrıcalıkları olmadan açın.",
    "AudioPilot dosyaları eksik. Tam paketi arşivden çıkarın veya yeniden yükleyin.",
    "AudioPilot dosyaları veya güncelleme durumu okunamadı. Kurtarma için AudioPilot'u kapatıp yeniden açın. Sorun sürerse tam paketi arşivden çıkarın veya yeniden yükleyin."
};

inline constexpr LauncherMessages kSpanish {
    "No se pudo iniciar AudioPilot.",
    "AudioPilot ya se está iniciando o actualizando. Espera a que termine y vuelve a intentarlo.",
    "Faltan archivos de AudioPilot o el estado de la actualización no es válido. Vuelve a abrir AudioPilot para recuperarlo o extrae o reinstala una copia completa.",
    "AudioPilot no pudo acceder a sus archivos. Revisa los permisos de la carpeta y vuelve a intentarlo.",
    "AudioPilot no pudo completar el inicio. Vuelve a intentarlo. Si el problema persiste, extrae o reinstala una copia completa.",
    "Abre AudioPilot sin privilegios de administrador para usar la versión portátil.",
    "Faltan archivos de AudioPilot. Extrae o reinstala una copia completa.",
    "No se pudieron leer los archivos de AudioPilot o el estado de la actualización. Cierra AudioPilot y vuelve a abrirlo. Si el problema persiste, extrae o reinstala una copia completa."
};

inline constexpr LauncherMessages kBrazilianPortuguese {
    "Não foi possível iniciar o AudioPilot.",
    "O AudioPilot já está sendo iniciado ou atualizado. Aguarde a conclusão e tente novamente.",
    "Há arquivos ausentes ou inválidos no AudioPilot ou no estado da atualização. Reabra o AudioPilot para recuperá-lo ou extraia ou reinstale uma cópia completa.",
    "O AudioPilot não conseguiu acessar os arquivos. Verifique as permissões da pasta e tente novamente.",
    "O AudioPilot não concluiu a inicialização. Tente novamente. Se o problema persistir, extraia ou reinstale uma cópia completa.",
    "Abra o AudioPilot sem privilégios de administrador para usar a versão portátil.",
    "Faltam arquivos do AudioPilot. Extraia ou reinstale uma cópia completa.",
    "Não foi possível ler os arquivos do AudioPilot ou o estado da atualização. Feche e reabra o AudioPilot para recuperá-lo. Se o problema persistir, extraia ou reinstale uma cópia completa."
};

inline constexpr LauncherMessages kGerman {
    "AudioPilot konnte nicht gestartet werden.",
    "AudioPilot wird bereits gestartet oder aktualisiert. Warten Sie, bis der Vorgang abgeschlossen ist, und versuchen Sie es erneut.",
    "Dateien von AudioPilot oder Angaben zum Updatestatus fehlen oder sind ungültig. Öffnen Sie AudioPilot zur Wiederherstellung erneut oder entpacken oder installieren Sie eine vollständige Kopie.",
    "AudioPilot konnte nicht auf die Dateien zugreifen. Prüfen Sie die Ordnerberechtigungen und versuchen Sie es erneut.",
    "Der Start von AudioPilot wurde nicht abgeschlossen. Versuchen Sie es erneut. Falls das Problem weiterhin besteht, entpacken oder installieren Sie eine vollständige Kopie.",
    "Öffnen Sie AudioPilot ohne Administratorrechte, um die portable Version zu verwenden.",
    "Dateien von AudioPilot fehlen. Entpacken oder installieren Sie eine vollständige Kopie.",
    "Die Dateien von AudioPilot oder der Updatestatus konnten nicht gelesen werden. Schließen Sie AudioPilot und öffnen Sie es zur Wiederherstellung erneut. Falls das Problem weiterhin besteht, entpacken oder installieren Sie eine vollständige Kopie."
};

inline constexpr LauncherMessages kFrench {
    "Impossible de démarrer AudioPilot.",
    "Un démarrage ou une mise à jour d’AudioPilot est déjà en cours. Attendez la fin de l’opération, puis réessayez.",
    "Des fichiers d’AudioPilot ou des données sur l’état de la mise à jour manquent ou sont invalides. Rouvrez AudioPilot pour le restaurer, ou extrayez ou réinstallez une copie complète.",
    "AudioPilot n’a pas pu accéder à ses fichiers. Vérifiez les autorisations du dossier, puis réessayez.",
    "AudioPilot n’a pas pu terminer son démarrage. Réessayez. Si le problème persiste, extrayez ou réinstallez une copie complète.",
    "Ouvrez AudioPilot sans droits d’administrateur pour utiliser la version portable.",
    "Il manque des fichiers d’AudioPilot. Extrayez ou réinstallez une copie complète.",
    "Impossible de lire les fichiers d’AudioPilot ou l’état de la mise à jour. Fermez puis rouvrez AudioPilot pour le restaurer. Si le problème persiste, extrayez ou réinstallez une copie complète."
};

inline constexpr LauncherMessages kRussian {
    "Не удалось запустить AudioPilot.",
    "AudioPilot уже запускается или обновляется. Дождитесь завершения и повторите попытку.",
    "Файлы AudioPilot или данные о состоянии обновления отсутствуют или повреждены. Снова откройте AudioPilot для восстановления либо заново распакуйте или установите полную версию.",
    "Нет доступа к файлам AudioPilot. Проверьте права доступа к папке и повторите попытку.",
    "Не удалось завершить запуск AudioPilot. Повторите попытку. Если проблема сохранится, заново распакуйте или установите полную версию.",
    "Запустите портативную версию AudioPilot без прав администратора.",
    "Отсутствуют файлы AudioPilot. Заново распакуйте или установите полную версию.",
    "Не удалось прочитать файлы AudioPilot или данные о состоянии обновления. Закройте и снова откройте AudioPilot для восстановления. Если проблема сохранится, заново распакуйте или установите полную версию."
};

inline constexpr LauncherMessages kJapanese {
    "AudioPilot を起動できませんでした。",
    "AudioPilot は起動中または更新中です。完了してからもう一度お試しください。",
    "AudioPilot のファイルまたは更新状態のデータが見つからないか、無効です。AudioPilot を開き直して復旧するか、パッケージ全体を再展開または再インストールしてください。",
    "AudioPilot のファイルにアクセスできませんでした。フォルダーのアクセス許可を確認して、もう一度お試しください。",
    "AudioPilot の起動が完了しませんでした。もう一度お試しください。問題が解決しない場合は、パッケージ全体を再展開または再インストールしてください。",
    "ポータブル版の AudioPilot は管理者権限を使わずに起動してください。",
    "AudioPilot のファイルが見つかりません。パッケージ全体を再展開または再インストールしてください。",
    "AudioPilot のファイルまたは更新状態のデータを読み取れませんでした。AudioPilot を閉じてから開き直して復旧してください。問題が解決しない場合は、パッケージ全体を再展開または再インストールしてください。"
};

inline constexpr LauncherMessages kSimplifiedChinese {
    "无法启动 AudioPilot。",
    "AudioPilot 正在启动或更新。请等待完成后重试。",
    "AudioPilot 文件或更新状态缺失或无效。请重新打开 AudioPilot 进行恢复，或重新解压或安装完整版本。",
    "AudioPilot 无法访问其文件。请检查文件夹权限后重试。",
    "AudioPilot 未能完成启动。请重试。若问题仍然存在，请重新解压或安装完整版本。",
    "请以非管理员身份打开 AudioPilot，以使用便携版启动器。",
    "缺少 AudioPilot 文件。请重新解压或安装完整版本。",
    "无法读取 AudioPilot 文件或更新状态。请关闭并重新打开 AudioPilot 进行恢复。若问题仍然存在，请重新解压或安装完整版本。"
};

inline constexpr LauncherMessages kPolish {
    "Nie udało się uruchomić programu AudioPilot.",
    "Trwa już uruchamianie lub aktualizowanie programu AudioPilot. Poczekaj na zakończenie tej operacji i spróbuj ponownie.",
    "Brakuje plików programu AudioPilot lub danych o stanie aktualizacji albo są one nieprawidłowe. Otwórz program ponownie, aby je odzyskać, lub jeszcze raz rozpakuj albo zainstaluj pełną wersję.",
    "AudioPilot nie ma dostępu do swoich plików. Sprawdź uprawnienia do folderu i spróbuj ponownie.",
    "Nie udało się dokończyć uruchamiania programu AudioPilot. Spróbuj ponownie. Jeśli problem nadal występuje, ponownie rozpakuj lub zainstaluj pełną wersję.",
    "Aby użyć przenośnego programu uruchamiającego, otwórz AudioPilot bez uprawnień administratora.",
    "Brakuje plików programu AudioPilot. Ponownie rozpakuj lub zainstaluj pełną wersję.",
    "Nie można odczytać plików programu AudioPilot lub danych o stanie aktualizacji. Zamknij program i otwórz go ponownie, aby je odzyskać. Jeśli problem nadal występuje, ponownie rozpakuj lub zainstaluj pełną wersję."
};

inline constexpr LauncherMessages kTraditionalChinese {
    "無法啟動 AudioPilot。",
    "AudioPilot 正在啟動或更新。請等候完成後再試一次。",
    "AudioPilot 檔案或更新狀態遺失或無效。請重新開啟 AudioPilot 以嘗試復原，或重新解壓縮或安裝完整版本。",
    "AudioPilot 無法存取檔案。請檢查資料夾權限後再試一次。",
    "AudioPilot 無法完成啟動。請再試一次。若問題持續發生，請重新解壓縮或安裝完整版本。",
    "若要使用可攜版啟動器，請以一般使用者身分開啟 AudioPilot。",
    "缺少 AudioPilot 檔案。請重新解壓縮或安裝完整版本。",
    "無法讀取 AudioPilot 檔案或更新狀態。請關閉並重新開啟 AudioPilot 以嘗試復原。若問題持續發生，請重新解壓縮或安裝完整版本。"
};

inline constexpr LauncherMessages kThai {
    "ไม่สามารถเริ่ม AudioPilot ได้",
    "AudioPilot กำลังเริ่มทำงานหรืออัปเดตอยู่ โปรดรอให้เสร็จสิ้นแล้วลองอีกครั้ง",
    "ไฟล์ของ AudioPilot หรือข้อมูลสถานะการอัปเดตหายไปหรือไม่ถูกต้อง เปิด AudioPilot อีกครั้งเพื่อกู้คืน หรือแตกไฟล์หรือติดตั้งโปรแกรมฉบับเต็มอีกครั้ง",
    "AudioPilot ไม่สามารถเข้าถึงไฟล์ได้ ตรวจสอบสิทธิ์การเข้าถึงโฟลเดอร์แล้วลองอีกครั้ง",
    "AudioPilot เริ่มทำงานไม่สำเร็จ โปรดลองอีกครั้ง หากยังพบปัญหา ให้แตกไฟล์หรือติดตั้งโปรแกรมฉบับเต็มอีกครั้ง",
    "หากต้องการใช้ตัวเปิดโปรแกรมรุ่นพกพา ให้เปิด AudioPilot โดยไม่ใช้สิทธิ์ผู้ดูแลระบบ",
    "ไฟล์ของ AudioPilot หายไป ให้แตกไฟล์หรือติดตั้งโปรแกรมฉบับเต็มอีกครั้ง",
    "ไม่สามารถอ่านไฟล์ของ AudioPilot หรือข้อมูลสถานะการอัปเดตได้ ปิดแล้วเปิด AudioPilot อีกครั้งเพื่อกู้คืน หากยังพบปัญหา ให้แตกไฟล์หรือติดตั้งโปรแกรมฉบับเต็มอีกครั้ง"
};

inline constexpr LauncherMessages kHindi {
    "AudioPilot शुरू नहीं हो सका।",
    "AudioPilot पहले से शुरू हो रहा है या अपडेट हो रहा है। प्रक्रिया पूरी होने के बाद फिर कोशिश करें।",
    "AudioPilot की फ़ाइलें या अपडेट की स्थिति उपलब्ध नहीं हैं या अमान्य हैं। इन्हें बहाल करने के लिए AudioPilot फिर खोलें या पूरी कॉपी दोबारा निकालें या इंस्टॉल करें।",
    "AudioPilot अपनी फ़ाइलें नहीं खोल सका। फ़ोल्डर की अनुमतियाँ जाँचें और फिर कोशिश करें।",
    "AudioPilot पूरी तरह शुरू नहीं हो सका। फिर कोशिश करें। अगर समस्या बनी रहे, तो पूरी कॉपी दोबारा निकालें या इंस्टॉल करें।",
    "पोर्टेबल लॉन्चर का इस्तेमाल करने के लिए AudioPilot को व्यवस्थापक अधिकारों के बिना खोलें।",
    "AudioPilot की कुछ फ़ाइलें नहीं मिलीं। पूरी कॉपी दोबारा निकालें या इंस्टॉल करें।",
    "AudioPilot की फ़ाइलें या अपडेट की स्थिति पढ़ी नहीं जा सकीं। इन्हें बहाल करने के लिए AudioPilot बंद करके फिर खोलें। अगर समस्या बनी रहे, तो पूरी कॉपी दोबारा निकालें या इंस्टॉल करें।"
};

inline constexpr LauncherMessages kIndonesian {
    "AudioPilot tidak dapat dimulai.",
    "AudioPilot sedang dimulai atau diperbarui. Tunggu hingga selesai, lalu coba lagi.",
    "Berkas AudioPilot atau status pembaruan hilang atau tidak valid. Buka kembali AudioPilot untuk memulihkannya, atau ekstrak atau instal ulang paket lengkap.",
    "AudioPilot tidak dapat mengakses berkasnya. Periksa izin folder, lalu coba lagi.",
    "AudioPilot gagal memulai. Coba lagi. Jika masalah berlanjut, ekstrak atau instal ulang paket lengkap.",
    "Buka AudioPilot tanpa hak administrator untuk menggunakan peluncur portabel.",
    "Berkas AudioPilot tidak ditemukan. Ekstrak atau instal ulang paket lengkap.",
    "Berkas AudioPilot atau status pembaruan tidak dapat dibaca. Tutup dan buka kembali AudioPilot untuk memulihkannya. Jika masalah berlanjut, ekstrak atau instal ulang paket lengkap."
};

inline constexpr LauncherMessages kUkrainian {
    "Не вдалося запустити AudioPilot.",
    "AudioPilot уже запускається або оновлюється. Дочекайтеся завершення й повторіть спробу.",
    "Файли AudioPilot або дані про стан оновлення відсутні чи пошкоджені. Для відновлення знову відкрийте AudioPilot або повторно розпакуйте чи встановіть повну версію.",
    "AudioPilot не вдалося отримати доступ до своїх файлів. Перевірте права доступу до папки й повторіть спробу.",
    "Не вдалося завершити запуск AudioPilot. Повторіть спробу. Якщо проблема не зникне, повторно розпакуйте чи встановіть повну версію.",
    "Щоб скористатися портативним засобом запуску, відкрийте AudioPilot без прав адміністратора.",
    "Бракує файлів AudioPilot. Повторно розпакуйте чи встановіть повну версію.",
    "Не вдалося прочитати файли AudioPilot або дані про стан оновлення. Для відновлення закрийте й знову відкрийте AudioPilot. Якщо проблема не зникне, повторно розпакуйте чи встановіть повну версію."
};

// Match the managed catalog's neutral languages and region/script-specific entries.
inline const LauncherMessages& GuiMessagesFor(LANGID language) noexcept {
    switch (PRIMARYLANGID(language)) {
        case LANG_ARABIC: return kArabic;
        case LANG_ITALIAN: return kItalian;
        case LANG_KOREAN: return kKorean;
        case LANG_TURKISH: return kTurkish;
        case LANG_POLISH: return kPolish;
        case LANG_HINDI: return kHindi;
        case LANG_INDONESIAN: return kIndonesian;
        case LANG_UKRAINIAN: return kUkrainian;
        case LANG_THAI: return kThai;
        case LANG_SPANISH: return kSpanish;
        case LANG_GERMAN: return kGerman;
        case LANG_FRENCH: return kFrench;
        case LANG_RUSSIAN: return kRussian;
        case LANG_JAPANESE: return kJapanese;
        case LANG_PORTUGUESE:
            if (SUBLANGID(language) == SUBLANG_PORTUGUESE_BRAZILIAN) return kBrazilianPortuguese;
            break;
        case LANG_CHINESE:
            if (language == LANG_CHINESE_SIMPLIFIED || SUBLANGID(language) == SUBLANG_CHINESE_SIMPLIFIED
                || SUBLANGID(language) == SUBLANG_CHINESE_SINGAPORE) return kSimplifiedChinese;
            if (language == LANG_CHINESE_TRADITIONAL || SUBLANGID(language) == SUBLANG_CHINESE_TRADITIONAL
                || SUBLANGID(language) == SUBLANG_CHINESE_HONGKONG || SUBLANGID(language) == SUBLANG_CHINESE_MACAU)
                return kTraditionalChinese;
            break;
    }
    return kEnglish;
}
#endif

} // namespace audiopilot::launcher
