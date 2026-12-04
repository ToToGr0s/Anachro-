using System;
using System.IO;
using UnityEngine;

namespace Anachronism.Core
{
    /// <summary>Lecture et écriture des réglages du joueur dans Application.persistentDataPath.</summary>
    public static class SettingsStore
    {
        private const string SettingsFileName = "settings.json";

        private static string SettingsPath => Path.Combine(Application.persistentDataPath, SettingsFileName);

        public static SettingsData LoadSettings()
        {
            string path = SettingsPath;
            if (!File.Exists(path))
                return new SettingsData();

            try
            {
                SettingsData data = JsonUtility.FromJson<SettingsData>(File.ReadAllText(path));
                if (data != null)
                    return data;
            }
            catch (Exception exception) when (exception is IOException or ArgumentException)
            {
                Debug.LogWarning($"[SettingsStore] {path} illisible, réglages par défaut : {exception.Message}");
            }
            return new SettingsData();
        }

        public static void SaveSettings(SettingsData data) => WriteSafely(SettingsPath, JsonUtility.ToJson(data, true));

        // Écrit à côté puis remplace : un plantage pendant l'écriture laisse l'ancien fichier intact.
        private static void WriteSafely(string path, string content)
        {
            string temporaryPath = path + ".tmp";
            try
            {
                File.WriteAllText(temporaryPath, content);
                if (File.Exists(path))
                    File.Replace(temporaryPath, path, null);
                else
                    File.Move(temporaryPath, path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[SettingsStore] Impossible d'écrire {path} : {exception.Message}");
            }
        }
    }
}
