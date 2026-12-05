namespace Nosfy.Engine
{
    /// <summary>
    /// A type named in a rules file, as in `parameters (string, Contoso.Order)`: a dotted name
    /// using metadata arity for generics, and the `using` namespaces searched when it doesn't
    /// resolve as written.
    /// </summary>
    public sealed class TypeName
    {
        public TypeName(string reference, params string[] imports)
        {
            Reference = reference;
            Imports = imports;
        }

        public string Reference { get; }

        public string[] Imports { get; }
    }
}
