using System;

namespace Anachronism.UI
{
    /// <summary>Relie un onglet du menu Options à PreferencesService.</summary>
    public interface ISettingsBinder : IDisposable
    {
        /// <summary>Affiche les valeurs actuelles sans déclencher de changement.</summary>
        void Refresh();
    }
}
