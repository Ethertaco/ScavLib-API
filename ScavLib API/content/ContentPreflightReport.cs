using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ScavLib.content
{
    public enum ContentPreflightSeverity { Warning, Pending, Error }

    public enum ContentPreflightStatus { Passed, Warning, Pending, Failed }

    /// <summary>A finding about one definition and field in a target installation.</summary>
    public sealed class ContentPreflightDiagnostic
    {
        public string Code { get; }
        public string Kind { get; }
        public string Id { get; }
        public string Owner { get; }
        public string Path { get; }
        public ContentPreflightSeverity Severity { get; }
        public string Message { get; }

        internal ContentPreflightDiagnostic(string code, string kind, string id, string owner,
            string path, ContentPreflightSeverity severity, string message)
        {
            Code = code;
            Kind = kind;
            Id = id;
            Owner = owner;
            Path = path;
            Severity = severity;
            Message = message;
        }

        public override string ToString() =>
            $"[{Severity} {Code}] {Kind} '{Id ?? "<missing>"}' ({Owner ?? "<unknown>"}) {Path}: {Message}";
    }

    public sealed class ContentPreflightResult
    {
        public ContentPreflightStatus Status { get; }
        public IReadOnlyList<ContentPreflightDiagnostic> Diagnostics { get; }

        internal ContentPreflightResult(IEnumerable<ContentPreflightDiagnostic> diagnostics)
        {
            var sorted = diagnostics.OrderBy(x => x.Kind, StringComparer.Ordinal)
                .ThenBy(x => x.Id, StringComparer.Ordinal).ThenBy(x => x.Path, StringComparer.Ordinal)
                .ThenBy(x => x.Code, StringComparer.Ordinal).ThenBy(x => x.Owner, StringComparer.Ordinal)
                .ThenBy(x => x.Message, StringComparer.Ordinal).ToArray();
            Diagnostics = Array.AsReadOnly(sorted);
            Status = sorted.Any(x => x.Severity == ContentPreflightSeverity.Error) ? ContentPreflightStatus.Failed :
                sorted.Any(x => x.Severity == ContentPreflightSeverity.Pending) ? ContentPreflightStatus.Pending :
                sorted.Length != 0 ? ContentPreflightStatus.Warning : ContentPreflightStatus.Passed;
        }
    }

    /// <summary>A read-only comparison against the supported standalone and CUCoreLib installations.</summary>
    public sealed class ContentPreflightReport
    {
        public ContentPreflightResult Standalone { get; }
        public ContentPreflightResult WithCcl { get; }

        internal ContentPreflightReport(ContentPreflightResult standalone, ContentPreflightResult withCcl)
        {
            Standalone = standalone;
            WithCcl = withCcl;
        }

        public override string ToString()
        {
            var text = new StringBuilder("Casualties: Unknown 1.0.2 content preflight");
            Append(text, "Standalone SLA", Standalone);
            Append(text, "SLA + CUCoreLib 1.1.x / 1.2.x", WithCcl);
            return text.ToString();
        }

        private static void Append(StringBuilder text, string name, ContentPreflightResult result)
        {
            text.AppendLine().Append(name).Append(": ").Append(result.Status);
            foreach (var diagnostic in result.Diagnostics)
                text.AppendLine().Append(diagnostic);
        }
    }
}
