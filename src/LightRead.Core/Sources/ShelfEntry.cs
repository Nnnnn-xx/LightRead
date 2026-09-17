using LightRead.Core.Legado;

namespace LightRead.Core.Sources;

/// <summary>书籍从哪里来。书架用它标明来源，也用它决定点开之后走哪个书源。</summary>
public enum BookSourceKind
{
    /// <summary>局域网里的 Legado 服务。</summary>
    Web,

    /// <summary>从本机文件导入、存在书库里的书。</summary>
    Local,
}

/// <summary>书架上的一行：一本书，加上它来自哪个书源。</summary>
public sealed record ShelfEntry(Book Book, BookSourceKind Kind);
