namespace Melomg.Domain.Kernel;

public static class IndexErrors
{
    public static Error OutOfIndexBounds(int index, int min, int max) =>
        new("Index.OutOfIndexBounds", $"Index {index} is out of valid 1-based bounds [{min}..{max}].", ErrorType.Validation);
    public static Error ItemNotFound(string id) =>
        new("Index.ItemNotFound", $"Item '{id}' was not found.", ErrorType.NotFound);
}
