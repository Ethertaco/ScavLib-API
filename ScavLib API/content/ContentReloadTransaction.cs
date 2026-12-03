using System;
using System.Collections.Generic;
using System.Linq;

namespace ScavLib.content
{
    internal sealed class ContentReloadTransaction
    {
        [ThreadStatic] private static ContentReloadBatch _registrationBatch;
        internal static ContentReloadBatch RegistrationBatch => _registrationBatch;

        internal static void GatherRegistrations(ContentReloadBatch batch, Action register)
        {
            if (!_declaring || _registrationBatch != null) throw new InvalidOperationException("A registration replay is already in progress.");
            _registrationBatch = batch;
            try { register(); }
            finally { _registrationBatch = null; }
        }

        private readonly Stack<Action> _restores = new Stack<Action>();
        private static bool _declaring;

        internal static IDisposable BeginDeclaration()
        {
            RequirePublication();
            _declaring = true;
            return new Declaration();
        }

        internal static void RequirePublication()
        {
            if (_declaring) throw new InvalidOperationException("Collect DLL definitions through ContentReloadBatch during Define.");
        }

        internal void Add(Action restore) => _restores.Push(restore);

        internal void Capture<T>(ICollection<T> collection)
        {
            var snapshot = collection.ToArray();
            Add(() =>
            {
                collection.Clear();
                foreach (var value in snapshot) collection.Add(value);
            });
        }

        internal void Rollback(Exception failure)
        {
            var errors = new List<Exception>();
            foreach (var restore in _restores)
                try { restore(); }
                catch (Exception ex) { errors.Add(ex.GetBaseException()); }
            if (errors.Count != 0)
                throw new AggregateException($"{failure.GetBaseException().Message} Rollback: " +
                    string.Join("; ", errors.Select(error => error.Message)), new[] { failure }.Concat(errors));
        }

        private sealed class Declaration : IDisposable
        {
            public void Dispose() => _declaring = false;
        }
    }
}
