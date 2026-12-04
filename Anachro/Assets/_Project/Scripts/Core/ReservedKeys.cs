namespace Anachronism.Core
{
    /// <summary>
    /// Touches lues directement par le code (menus, panneaux de dev, affichage) : le joueur ne peut pas les donner à une
    /// action, sinon un appui déclencherait deux choses à la fois.
    /// </summary>
    public static class ReservedKeys
    {
        public static readonly string[] Paths =
        {
            "<Keyboard>/anyKey", "<Keyboard>/escape", "<Keyboard>/f1", "<Keyboard>/f2", "<Keyboard>/f5", "<Keyboard>/f7",
            "<Keyboard>/f11", "<Mouse>/press"
        };
    }
}
