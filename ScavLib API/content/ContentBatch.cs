using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ScavLib.compat.ccl;
using ScavLib.item;
using ScavLib.liquid;
using ScavLib.recipe;

namespace ScavLib.content
{
    /// <summary>Controls how a batch treats an ID already published through SLA.</summary>
    public enum ContentRegistrationMode
    {
        /// <summary>Requires an unused ID.</summary>
        Create,
        /// <summary>Requires an existing definition with the same owner and identity.</summary>
        Update,
        /// <summary>Creates a free ID or replaces a matching definition owned by the same mod.</summary>
        Overwrite
    }

    /// <summary>Validates and publishes item, liquid and named recipe builders on the game thread.</summary>
    /// <remarks>
    /// Submit captures the supplied builders and returns this live result. Entries stay in Add order.
    /// Known validation errors prevent the batch from writing. A publication error stops subsequent
    /// entries; already published entries retain their successful result.
    /// </remarks>
    public sealed class ContentBatch
    {
        private static readonly Queue<ContentBatch> Pending = new Queue<ContentBatch>();
        private static int _gameThread;
        private static bool _flushing;

        private readonly List<Func<Entry>> _sources = new List<Func<Entry>>();
        private Entry[] _entries;
        private ContentRegistrationResult[] _results;

        private ContentBatch() { }

        public static ContentBatch Create() => new ContentBatch();

        /// <summary>One result per submitted definition, in the order it was added.</summary>
        public IReadOnlyList<ContentRegistrationResult> Results { get; private set; } = Array.Empty<ContentRegistrationResult>();

        /// <summary>The preflight for the active backend, available once the game tables are ready.</summary>
        public ContentPreflightResult Validation { get; private set; }

        public ContentRegistrationStatus Status { get; private set; }

        public ContentBatch Add(CustomItemBuilder builder, ContentRegistrationMode mode = ContentRegistrationMode.Create)
        {
            if (builder == null) throw new ArgumentNullException(nameof(builder));
            return AddSource(mode, () =>
            {
                var copy = builder.CopyForBatch();
                return new Entry(copy.SnapshotForPreflight(), mode, 1, () => { copy.Register(); return copy.RegistrationResult; });
            });
        }

        public ContentBatch Add(CustomLiquidBuilder builder, ContentRegistrationMode mode = ContentRegistrationMode.Create)
        {
            if (builder == null) throw new ArgumentNullException(nameof(builder));
            return AddSource(mode, () =>
            {
                var copy = builder.CopyForBatch();
                return new Entry(copy.SnapshotForPreflight(), mode, 0, () => { copy.Register(); return copy.RegistrationResult; });
            });
        }

        public ContentBatch Add(RecipeBuilder builder, ContentRegistrationMode mode = ContentRegistrationMode.Create)
        {
            if (builder == null) throw new ArgumentNullException(nameof(builder));
            return AddSource(mode, () =>
            {
                var definition = builder.SnapshotForPreflight();
                definition.OriginalRecipe = null;
                definition.AlreadyAccepted = false;
                return new Entry(definition, mode, 2, () => CustomRecipeRegistry.RegisterInBatch(definition));
            });
        }

        private ContentBatch AddSource(ContentRegistrationMode mode, Func<Entry> capture)
        {
            if (Status != ContentRegistrationStatus.NotRequested)
                throw new InvalidOperationException("This batch has already been submitted.");
            if (!Enum.IsDefined(typeof(ContentRegistrationMode), mode)) throw new ArgumentOutOfRangeException(nameof(mode));
            _sources.Add(capture);
            return this;
        }

        /// <summary>Submits this batch once and returns its live results. SLA logs failures when the batch is processed.</summary>
        public ContentBatch Submit()
        {
            ContentReloadTransaction.RequirePublication();
            if (Thread.CurrentThread.ManagedThreadId != _gameThread)
                throw new InvalidOperationException("Submit the batch on the game thread after SLA initializes.");
            if (Status != ContentRegistrationStatus.NotRequested) return this;
            if (_sources.Count == 0) throw new InvalidOperationException("Add a content builder before submitting the batch.");

            _entries = _sources.Select(capture => capture()).ToArray();
            _sources.Clear();
            _results = _entries.Select(x => Identify(ContentRegistrationResult.Pending, x.Definition)).ToArray();
            Results = Array.AsReadOnly(_results);
            Status = ContentRegistrationStatus.Pending;
            Pending.Enqueue(this);
            FlushPending();
            return this;
        }

        internal static void CaptureGameThread() => _gameThread = Thread.CurrentThread.ManagedThreadId;

        internal static void FlushPending()
        {
            if (_flushing || Pending.Count == 0) return;
            _flushing = true;
            try
            {
                while (Pending.Count != 0 &&
                    ((CclContentBackend.Initialized && CustomRecipeRegistry.IsReady) || CclContentBackend.UnavailableReason != null))
                    Pending.Dequeue().Publish();
            }
            finally { _flushing = false; }
        }

        private void Publish()
        {
            try
            {
                if (CclContentBackend.UnavailableReason is string unavailable)
                {
                    FailRemaining("BackendUnavailable", "backend", unavailable);
                    return;
                }

                Validation = ContentPreflight.CheckRegistration(_entries.Select(x => x.Definition).ToArray());
                if (Validation.Status == ContentPreflightStatus.Failed || Validation.Status == ContentPreflightStatus.Pending)
                {
                    var blockers = Validation.Diagnostics.Where(issue => issue.Severity != ContentPreflightSeverity.Warning).ToArray();
                    foreach (var issue in blockers)
                        ScavLibPlugin.Log?.LogError(issue.ToString());

                    for (int i = 0; i < _entries.Length; i++)
                    {
                        var definition = _entries[i].Definition;
                        var finding = blockers.FirstOrDefault(x => x.Kind == definition.Kind &&
                            x.Id == Identity(definition) && x.Owner == definition.Owner);
                        _results[i] = finding == null
                            ? Failure(definition, "BatchRejected", "batch", "Resolve the other validation errors before publishing this batch.", log: false)
                            : Failure(definition, finding.Code, finding.Path, finding.Message, log: false);
                    }
                    return;
                }

                // Publish dependency providers first. Recipe replacements settle before new variants are appended.
                foreach (int index in Enumerable.Range(0, _entries.Length).OrderBy(i => _entries[i].Order)
                    .ThenBy(i => _entries[i].Definition.PreviousRecipe == null))
                {
                    var entry = _entries[index];
                    var outcome = entry.Publish();
                    _results[index] = outcome.Status == ContentRegistrationStatus.Pending
                        ? Failure(entry.Definition, "UnexpectedPending", "registration", "The game left the ready registration phase.")
                        : Identify(outcome, entry.Definition);
                    if (_results[index].Status != ContentRegistrationStatus.Registered)
                    {
                        FailRemaining("BatchInterrupted", "batch", $"Publication stopped after '{Identity(entry.Definition)}' failed.", log: false);
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                FailRemaining("BatchFailed", "batch", ex.GetBaseException().Message);
            }
            finally
            {
                Status = _results.All(x => x.Status == ContentRegistrationStatus.Registered) ?
                    ContentRegistrationStatus.Registered : ContentRegistrationStatus.Failed;
                _entries = null;
            }
        }

        private void FailRemaining(string code, string path, string message, bool log = true)
        {
            for (int i = 0; i < _entries.Length; i++)
                if (_results[i].Status == ContentRegistrationStatus.Pending)
                    _results[i] = Failure(_entries[i].Definition, code, path, message, log);
        }

        private static string Identity(ContentPreflightDefinition definition) => definition.Id ?? definition.Recipe?.result.id;

        private static ContentRegistrationResult Failure(ContentPreflightDefinition definition, string code, string path, string reason, bool log = true) =>
            ContentRegistrationResult.Failed(definition.Kind, Identity(definition), definition.Owner, reason, path, code, log);

        private static ContentRegistrationResult Identify(ContentRegistrationResult result, ContentPreflightDefinition definition) =>
            result.ForContent(definition.Kind, Identity(definition), definition.Owner);

        private sealed class Entry
        {
            internal readonly ContentPreflightDefinition Definition;
            internal readonly int Order;
            internal readonly Func<ContentRegistrationResult> Publish;

            internal Entry(ContentPreflightDefinition definition, ContentRegistrationMode mode, int order,
                Func<ContentRegistrationResult> publish)
            {
                Definition = definition;
                Definition.Operation = mode;
                Order = order;
                Publish = publish;
            }
        }
    }
}
