using System.Collections.ObjectModel;

namespace SolutionBrowser.Models
{
    /// <summary>A folder or solution item displayed in the hierarchical solution browser.</summary>
    public sealed class SolutionTreeNode
    {
        public SolutionTreeNode(string name, string fullPath, SolutionEntry? solution = null)
        {
            Name = name;
            FullPath = fullPath;
            Solution = solution;
        }

        public string Name { get; set; }
        public string FullPath { get; set; }
        public SolutionEntry? Solution { get; }
        public bool IsSolution => Solution != null;
        public bool IsExpanded { get; set; }
        public ObservableCollection<SolutionTreeNode> Children { get; } = new ObservableCollection<SolutionTreeNode>();
        public string Glyph => IsSolution ? "\uE8A5" : "\uE8B7";
        public string ToolTipText => IsSolution ? Solution!.FullPath : FullPath;

        public void ReplaceChildren(System.Collections.Generic.IEnumerable<SolutionTreeNode> children)
        {
            Children.Clear();
            foreach (var child in children)
            {
                Children.Add(child);
            }
        }
    }
}
