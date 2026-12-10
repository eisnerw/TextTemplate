// These legacy annotation names are reserved for the compiler and runtime.
internal static class IntrinsicAnnotations
{
    internal static bool Contains(string name) => name is
        "@BulletMode" or "@BulletStyle" or "@DateFormat" or "@DateTest" or "@Debug" or "@DefaultIndent" or
        "@EncodeDataFor" or "@Falsy" or "@Include" or "@MissingValue" or "@MultilineStyle" or "@ValueFunction";
}
