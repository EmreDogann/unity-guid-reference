using System;
using System.Collections.Generic;
using System.Linq;
using Unity.ProjectAuditor.Editor;
using Unity.ProjectAuditor.Editor.Core;

namespace EmreeDev.UnityGuidReference.Editor
{
    /// <summary>
    ///     Shows broken references in Project Auditor. Unity finds this class by its base class, and only runs it in
    ///     projects that have the Project Auditor Rules package.
    /// </summary>
    internal sealed class BrokenReferenceAnalyzer : AssetsModuleAnalyzer
    {
        internal const string IssueId = "UGR0001";

        private static readonly Descriptor Issue = new Descriptor(IssueId, "Cross scene reference to a missing object", Areas.Quality,
            "A <b>cross scene reference</b> points to an object that no longer exists, so it always returns null. The object or its scene was deleted.",
            "Assign another object to the reference, or clear it.")
        {
            MessageFormat = "'{0}' no longer exists, but '{1}' still references it in '{2}'",
            DefaultSeverity = Severity.Major,
            FixerLabel = "Select Object",
            Fixer = (issue, _) =>
            {
                BrokenReferenceFinder.SelectHolder(issue.Location.Path, issue.Location.Line);

                // Returning true would mark the issue as fixed.
                return false;
            }
        };

        private AnalysisParams _analysis;
        private BrokenReferenceFinder _finder;

        public override void Initialize(Action<Descriptor> registerDescriptor)
        {
            registerDescriptor(Issue);
        }

        /// <summary>Unity calls this once for each asset in the project.</summary>
        public override IEnumerable<ReportItem> Analyze(AssetAnalysisContext context)
        {
            if (!context.IsDescriptorEnabled(Issue))
            {
                return Array.Empty<ReportItem>();
            }

            // Unity doesn't tell when a new analysis starts, but it makes new parameters for each one.
            if (_analysis != context.Params)
            {
                _analysis = context.Params;
                _finder = new BrokenReferenceFinder();
            }

            return _finder.FindInFile(context.AssetPath).Select(broken => (ReportItem)context
                .CreateIssue(IssueCategory.AssetIssue, IssueId, broken.TargetName, broken.HolderName, broken.PropertyPath)
                .WithLocation(context.AssetPath, broken.HolderId));
        }
    }
}
