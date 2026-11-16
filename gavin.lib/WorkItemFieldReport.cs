namespace Gavin.Lib;

public static class WorkItemFieldReport
{
    public static IReadOnlyList<string> Lines(
        IReadOnlyList<FieldValue> values,
        IReadOnlyDictionary<string, string> sourceFileByKey,
        WorkItemWriteResult result) =>
    [
        .. values
            .Where(value => sourceFileByKey.ContainsKey(value.Field.Key) && result.Supplied.Contains(value.Field.Key))
            .Select(value => $"send  {value.Field.Key} -> {value.Field.RefName}   (from {sourceFileByKey[value.Field.Key]})"),
        .. result.Unchanged.Select(key => $"same  {key} (already holds this value, not sent)"),
    ];
}
