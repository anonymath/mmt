namespace Workbench.Debug;

/// <summary>値の位置がわからない版。文は画面側で作る。</summary>
public sealed class UnsupportedEngineException(string path) : Exception("Unsupported engine: " + path)
{
    public string Path => path;
}

public sealed class RecordingWriteException(Exception inner) : IOException("Could not write the recording: " + inner.Message, inner);
