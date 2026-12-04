using Anachronism.Core;
using Anachronism.UI;
using UnityEngine;
using UnityEngine.UIElements;
using Button = UnityEngine.UIElements.Button;
using Slider = UnityEngine.UIElements.Slider;
using Toggle = UnityEngine.UIElements.Toggle;

namespace Anachronism
{
    public class InGameUI : Menus_base_functions
    {
        private string deregulationStaticText = "Dérèglement : ";
        // Mis de côté (non utilisés) : les noms des outils (Petit, Moyen, Grand) sont maintenant le texte des boutons
        // dans PlayMenu.uxml. Gardés pour l'instant.
        private string bigDregulationStaticText = "grand";
        private string mediumDregulationStaticText = "moyen";
        private string smallDregulationStaticText = "petit";
        private string fullStaticText = "prêt";
        
        public bool isFugitive;
        public string mainMenuScene;

        private bool isPopUpOpen;

        // Menu pause, pop-up ou options ouverts (Échap, géré par InGameUIBridge).
        public bool IsPaused => pauseGroup.style.display == DisplayStyle.Flex
                                || popUpGroup.style.display == DisplayStyle.Flex
                                || Settings.style.display == DisplayStyle.Flex;

        // Saisie d'une touche dans les options : Échap l'annule, il ne doit pas aussi reculer d'un menu.
        public bool IsCapturingKeys => _optionsMenu.IsCapturingKeys;
        
        //in game
        private VisualElement inGameUIGroup;
        private ProgressBar deregulationProgressBar;
        private Label timer;
        
        //deregulation tools
        private VisualElement deregulationToolsGroup;
        private Button bigTool;
        private Button mediumTool;
        private Button smallTool;
        private ProgressBar bigToolProgressBar;
        private ProgressBar mediumToolProgressBar;
        private ProgressBar smallToolProgressBar;
        
        //pause menu
        private VisualElement pauseGroup;
        private Button resumeButton;
        private Button settingsButton;
        private Button quitButton;
        
        //pop-up
        private VisualElement popUpGroup;
        private Button mainMenuButton;
        private Button quitQuitButton;
        
        //settings
        private VisualElement Settings;
        // Mis de côté (plus branchés) : le volume et le plein écran sont gérés par OptionsMenu
        // (AudioSettingsBinder, GraphicsSettingsBinder) et PreferencesService. Gardés pour l'instant.
        private Slider masterVolumeSlider;
        private Toggle fullScreenToggle;
        private Button closeButton;
        private OptionsMenu _optionsMenu;
        
        private void OnEnable()
        {
            // Relu à chaque activation : UIDocument reconstruit son arbre, les éléments d'avant seraient morts.
            initialize();
            
            //in game
            inGameUIGroup = root.Q<VisualElement>("inGameGroup");
            deregulationProgressBar = root.Q<ProgressBar>("deregulationBar");
            timer = root.Q<Label>("timer");

            //deregulation tools
            // Toujours lus, même pour le chasseur : sinon deregulationToolsGroup reste null et CloseMenu plante plus bas.
            deregulationToolsGroup = root.Q<VisualElement>("anachronismToolsGroup");
            bigTool = root.Q<Button>("bigDisruptionButton");
            mediumTool = root.Q<Button>("mediumDisruptionButton");
            smallTool = root.Q<Button>("smallDisruptionButton");
            bigToolProgressBar = root.Q<ProgressBar>("bigDisruptionBar");
            mediumToolProgressBar = root.Q<ProgressBar>("mediumDisruptionBar");
            smallToolProgressBar = root.Q<ProgressBar>("smallDisruptionBar");

            //pause
            pauseGroup = root.Q<VisualElement>("pauseMenuGroup");
            resumeButton = root.Q<Button>("resumeButton");
            settingsButton = root.Q<Button>("settingsButton");
            quitButton = root.Q<Button>("quitButton");

            //pop up
            popUpGroup = root.Q<VisualElement>("popUpGroup");
            mainMenuButton = root.Q<Button>("mainMenuButton");
            quitQuitButton = root.Q<Button>("quitQuitButton");

            //settings
            Settings = root.Q<VisualElement>("settingsGroup");
            closeButton = root.Q<Button>("closeButton");
            _optionsMenu = new OptionsMenu(Settings);
            
            OpenMenu(inGameUIGroup);
            SetFugitive(isFugitive);
            CloseMenu(pauseGroup);
            CloseMenu(popUpGroup);
            CloseMenu(Settings);

            //deregulation tools
            // Abonnés dans tous les cas : en ligne, le rôle arrive après OnEnable (SetFugitive).
            bigTool.RegisterCallback<ClickEvent>(OnBigToolClicked);
            mediumTool.RegisterCallback<ClickEvent>(OnMediumToolClicked);
            smallTool.RegisterCallback<ClickEvent>(OnSmallToolClicked);
            
            //pause
            resumeButton.RegisterCallback<ClickEvent>(OnResume);
            settingsButton.RegisterCallback<ClickEvent>(OnSettings);
            quitButton.RegisterCallback<ClickEvent>(OnQuit);
            
            //pop up
            mainMenuButton.RegisterCallback<ClickEvent>(OnMainMenu);
            quitQuitButton.RegisterCallback<ClickEvent>(OnQuitQuit);
            
            //settings
            closeButton.RegisterCallback<ClickEvent>(OnClose);
        }

        private void OnDisable()
        {
            //deregulation tools
            bigTool.UnregisterCallback<ClickEvent>(OnBigToolClicked);
            mediumTool.UnregisterCallback<ClickEvent>(OnMediumToolClicked);
            smallTool.UnregisterCallback<ClickEvent>(OnSmallToolClicked);
            
            //pause
            resumeButton.UnregisterCallback<ClickEvent>(OnResume);
            settingsButton.UnregisterCallback<ClickEvent>(OnSettings);
            quitButton.UnregisterCallback<ClickEvent>(OnQuit);
            
            //pop up
            mainMenuButton.UnregisterCallback<ClickEvent>(OnMainMenu);
            quitQuitButton.UnregisterCallback<ClickEvent>(OnQuitQuit);
            
            //settings
            closeButton.UnregisterCallback<ClickEvent>(OnClose);
            _optionsMenu.Dispose();

        }
        
        //events--------------------------------------------------------------------------------------------------------
        //deregulation tools
        // TODO (Hanaé) : les tailles se choisissent au clavier (1/2/3, molette) ; ces boutons ne servent qu'à l'affichage
        // tant que la souris est capturée en jeu. À brancher ou à changer en simples éléments.
        private void OnBigToolClicked(ClickEvent clicked)
        {
            //throw event
        }
        private void OnMediumToolClicked(ClickEvent clicked)
        {
            //throw event
        }
        private void OnSmallToolClicked(ClickEvent clicked)
        {
            //throw event
        }
        
        //pause
        private void OnResume(ClickEvent clicked)
        {
            if (isPopUpOpen == false)
            {
                ClosePause();
            }
        }
        private void OnSettings(ClickEvent clicked)
        {
            if (isPopUpOpen == false)
            {
                _optionsMenu.Refresh();
                OpenMenu(Settings);
                CloseMenu(pauseGroup);
            }
        }
        private void OnQuit(ClickEvent clicked)
        {
            if (isPopUpOpen == false)
            {
                OpenMenu(popUpGroup);
                isPopUpOpen = true;
            }
        }
            
        //pop up
        private void OnMainMenu(ClickEvent clicked)
        {
            ClosePause();
            LoadScene();
        }
        private void OnQuitQuit(ClickEvent clicked)
        {
            ExitGame();
        }
            
        //settings
        // Mis de côté (plus abonnés) : remplacés par OptionsMenu, qui relie tous les réglages du menu Options.
        private void OnMasterVolumeChanged(ChangeEvent<float> changed)
        {
            ChangeVolume(masterVolumeSlider);
        }

        private void OnFullScreenToggleChanged(ChangeEvent<bool> changed)
        {
            FullScreen(fullScreenToggle.value);
        }

        private void OnClose(ClickEvent clicked) => CloseSettings();

        private void CloseSettings()
        {
            _optionsMenu.Save();
            OpenMenu(pauseGroup);
            CloseMenu(Settings);
        }
        
        //functions-----------------------------------------------------------------------------------------------------
        //some functions here are to be used from other programs
        //in game
        public void UpdateDeregulationBar(float factor)
        {
            // La barre va de 0 à 100 par défaut : factor (0 à 1) seul la laissait presque vide.
            deregulationProgressBar.value = factor * deregulationProgressBar.highValue;
            deregulationProgressBar.title = deregulationStaticText + (int)(factor*100) + "%";
        }

        public void UpdateTimer(int minutes, int seconds)
        {
            timer.text = minutes.ToString("00") + ":" + seconds.ToString("00");
        }
            
        //deregulation tools
        public void UpdateDeregulationBar(ProgressBar bar, float factor)
        {
            bar.value = factor * bar.highValue;
            if (factor < 1)
            {
                bar.title = (int)(factor * 100) + "%";
            }
            else
            {
                bar.title = fullStaticText;
            }
        }
        
        //online : rôle et menu pause, appelés par InGameUIBridge
        public void SetFugitive(bool fugitive)
        {
            isFugitive = fugitive;
            if (isFugitive)
            {
                OpenMenu(deregulationToolsGroup);
            }
            else
            {
                CloseMenu(deregulationToolsGroup);
            }
        }

        public void OpenPause()
        {
            OpenMenu(pauseGroup);
            CloseMenu(inGameUIGroup);
            // La souris sert au menu ; le joueur local coupe ses entrées en écoutant GameMenuState.
            UnityEngine.Cursor.lockState = CursorLockMode.None;
            UnityEngine.Cursor.visible = true;
            GameMenuState.SetOpen(true);
        }

        // Échap ferme aussi la pop-up et les options : la pop-up n'avait pas de bouton annuler.
        public void ClosePause()
        {
            _optionsMenu.Save();
            CloseMenu(pauseGroup);
            CloseMenu(popUpGroup);
            CloseMenu(Settings);
            isPopUpOpen = false;
            OpenMenu(inGameUIGroup);
            GameMenuState.SetOpen(false);
        }

        // Échap recule d'un cran : options ou pop-up → menu pause → jeu.
        public void Back()
        {
            if (Settings.style.display == DisplayStyle.Flex)
            {
                CloseSettings();
            }
            else if (isPopUpOpen)
            {
                CloseMenu(popUpGroup);
                isPopUpOpen = false;
            }
            else
            {
                ClosePause();
            }
        }

        //pop up
        protected void LoadScene()
        {
            LeaveOnlineGame(mainMenuScene);
        }

        protected void ExitGame()
        {
            Application.Quit();
        }

        //settings
        // Mis de côté (plus appelés) : le plein écran passe par PreferencesService.IsFullScreen (sauvegardé dans settings.json),
        // le volume par PreferencesService et le mixer AM_Main (AudioMixerController). Gardés pour l'instant.
        private void FullScreen(bool fullscreen)
        {
            Screen.fullScreen = fullscreen;
        }

        private void ChangeVolume(Slider volumeSlider) //might add a parameter for the associated volume producer
        {
            float volume = volumeSlider.value;
            //complete function below
            // TODO (Hanaé) : brancher le volume général (le curseur ne fait encore rien).

        }
    }
}
