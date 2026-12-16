using System.Collections.ObjectModel;
using CrossroadsGameLauncher.Models;

namespace CrossroadsGameLauncher;

public sealed class GameGroup : ObservableCollection<GameEntry>
{
    public string Name { get; }

    public GameGroup(string name, IEnumerable<GameEntry> games)
        : base(games)
    {
        Name = name;
    }
}
