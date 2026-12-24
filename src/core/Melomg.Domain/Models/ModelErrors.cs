using Melomg.Domain.Kernel;

namespace Melomg.Domain.Models;

public static class ModelErrors
{
    public static Error NotFound(string path) => new("Model.NotFound", $"ONNX model file '{path}' was not found.", ErrorType.NotFound);
    public static Error InvalidModelFormat(string path, string reason) => new("Model.InvalidModelFormat", $"File '{path}' is not a valid ONNX model: {reason}", ErrorType.Validation);
    public static Error InvalidThreshold(string name, double value, double min, double max) => new("Model.InvalidThreshold", $"ONNX {name} threshold {value:F2} must be within [{min:F2}..{max:F2}].", ErrorType.Validation);
}

public static class RuntimeErrors
{
    public static Error InvalidProvider(string raw) => new("Runtime.InvalidProvider", $"Execution provider '{raw}' is unsupported. Allowed values: directml, cpu.", ErrorType.Validation);
    public static Error InstallFailed(string reason) => new("Runtime.InstallFailed", $"Failed to install ONNX Runtime: {reason}", ErrorType.Failure);
    public static Error LoadFailed(string reason) => new("Runtime.LoadFailed", $"Failed to load ONNX Runtime: {reason}", ErrorType.Failure);
    public static Error UninstallFailed(string reason) => new("Runtime.UninstallFailed", $"Failed to uninstall ONNX Runtime: {reason}", ErrorType.Failure);
}
