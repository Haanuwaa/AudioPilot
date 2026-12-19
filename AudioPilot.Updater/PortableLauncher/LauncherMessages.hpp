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

// Match the managed catalog's neutral languages and region/script-specific entries.
inline const LauncherMessages& GuiMessagesFor(LANGID language) noexcept {
    switch (PRIMARYLANGID(language)) {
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
            break;
    }
    return kEnglish;
}
#endif

} // namespace audiopilot::launcher
