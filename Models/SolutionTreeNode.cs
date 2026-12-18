using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.ComponentModel;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;

namespace SolutionBrowser.Models
{
    /// <summary>A folder or solution item displayed in the hierarchical solution browser.</summary>
    public sealed class SolutionTreeNode : INotifyPropertyChanged
    {
        private string _name;
        private string _fullPath;
        private bool _isExpanded;

        public SolutionTreeNode(string name, string fullPath, SolutionEntry? solution = null)
        {
            _name = name;
            _fullPath = fullPath;
            Solution = solution;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Name
        {
            get => _name;
            set
            {
                if (string.Equals(_name, value, StringComparison.Ordinal)) return;
                _name = value;
                OnPropertyChanged(nameof(Name));
            }
        }

        public string FullPath
        {
            get => _fullPath;
            set
            {
                if (string.Equals(_fullPath, value, StringComparison.Ordinal)) return;
                _fullPath = value;
                OnPropertyChanged(nameof(FullPath));
                OnPropertyChanged(nameof(ToolTipText));
            }
        }

        public SolutionEntry? Solution { get; }
        public bool IsSolution => Solution != null;

        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (_isExpanded == value) return;
                _isExpanded = value;
                OnPropertyChanged(nameof(IsExpanded));
                OnPropertyChanged(nameof(IconMoniker));
            }
        }

        public ObservableCollection<SolutionTreeNode> Children { get; } = new ObservableCollection<SolutionTreeNode>();

        /// <summary>Returns a native Visual Studio project icon or open/closed folder icon.</summary>
        public ImageMoniker IconMoniker => Solution != null
            ? Solution.IconMoniker
            : (IsExpanded ? KnownMonikers.FolderOpened : KnownMonikers.FolderClosed);

        public string ToolTipText => IsSolution ? Solution!.FullPath : FullPath;

        public void ReplaceChildren(IEnumerable<SolutionTreeNode> children)
        {
            Children.Clear();
            foreach (var child in children)
            {
                Children.Add(child);
            }
        }

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
