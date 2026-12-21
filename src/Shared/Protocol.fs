/// The messages exchanged between the window (in devenv) and the host process that evaluates F#.
/// Linked into both, so the two ends cannot drift apart. Transport: JSON-RPC (StreamJsonRpc,
/// Newtonsoft formatter, header-delimited) over a named pipe the window creates a name for.
/// Records are CLIMutable so the formatter can build them; field names are the wire names.
/// Lines are 1-based and columns 0-based, as in the F# compiler, unless a field says otherwise.
namespace FSharp.Interactive.Protocol

open System

module Methods =
    // Window -> host requests.
    [<Literal>]
    let Initialize = "fsi/initialize"

    [<Literal>]
    let Execute = "fsi/execute"

    [<Literal>]
    let Interrupt = "fsi/interrupt"

    /// The width, in characters, that values are laid out to (fsi.PrintWidth). One int argument.
    [<Literal>]
    let SetPrintWidth = "fsi/setPrintWidth"

    [<Literal>]
    let Complete = "fsi/complete"

    [<Literal>]
    let CompletionDetail = "fsi/completionDetail"

    [<Literal>]
    let QuickInfo = "fsi/quickInfo"

    [<Literal>]
    let SignatureHelp = "fsi/signatureHelp"

    [<Literal>]
    let Check = "fsi/check"

    [<Literal>]
    let Expand = "fsi/expand"

    [<Literal>]
    let Table = "fsi/table"

    /// The numbers of a chartable value (ValueInfo.chartable). HandleRequest → ChartResult.
    [<Literal>]
    let Chart = "fsi/chart"

    /// The picture of an image value (ValueInfo.image). HandleRequest → ImageResult.
    [<Literal>]
    let Image = "fsi/image"

    [<Literal>]
    let Variables = "fsi/variables"

    [<Literal>]
    let Shutdown = "fsi/shutdown"

    // Host -> window.
    /// Request: text the program wrote to the console. The window replies when it has room for
    /// more, and the host sends the next text after the reply.
    [<Literal>]
    let Output = "window/output"

    /// Request: the program reads standard input; the window asks the user for a line.
    [<Literal>]
    let ReadLine = "window/readLine"

module CommandLine =
    [<Literal>]
    let Pipe = "--pipe:"

    [<Literal>]
    let Parent = "--parent:"

    /// Everything after this goes to the F# Interactive session as its command line.
    [<Literal>]
    let SessionArguments = "--"

[<CLIMutable>]
type Diagnostic =
    {
        /// "error", "warning" or "info".
        severity: string
        message: string
        /// The FS number, e.g. 39 for FS0039. 0 when there is none.
        code: int
        fileName: string
        startLine: int
        startColumn: int
        endLine: int
        endColumn: int
    }

[<CLIMutable>]
type InitializeResult =
    {
        processId: int
        /// RuntimeInformation.FrameworkDescription, e.g. ".NET 11.0.1".
        runtime: string
        architecture: string
        /// FSharp.Compiler.Service product version.
        compilerVersion: string
        /// The newest F# language version the compiler supports.
        languageVersion: string
        /// The assembly version of the session's FSharp.Core, e.g. "11.0.0.0": a library built
        /// against a newer one can fail in the session.
        fsharpCoreVersion: string
        workingDirectory: string
        /// Session creation and warm-up, in milliseconds.
        startupMilliseconds: float
        /// The session's own startup messages, such as the output of --use scripts.
        startupOutput: string
        /// Diagnostics of startup scripts (--use, --load), if any.
        startupDiagnostics: Diagnostic[]
    }

[<CLIMutable>]
type ExecuteRequest =
    {
        code: string
        /// The file the code comes from, when the window sends a selection from an editor; else null.
        sourcePath: string
        /// The 1-based line of sourcePath where the code starts; 0 when there is no file.
        startLine: int
        /// The session changes to this directory first (as #silentCd), so that relative #load and
        /// #r paths resolve as in the script; null to stay where it is.
        directory: string
        /// Break into the debugger before the code runs (#dbgbreak).
        debugBreak: bool
    }

[<CLIMutable>]
type ErrorInfo =
    {
        typeName: string
        message: string
        /// The exception's ToString(): message, inner exceptions and stack trace.
        text: string
    }

/// A value, or a row of an expanded value. `handle` is 0 when there is nothing to expand.
[<CLIMutable>]
type ValueInfo =
    {
        /// A binding name, a field name, or an index such as "[3]".
        name: string
        /// The type as F# writes it, e.g. "int list".
        typeName: string
        /// A one-line preview.
        text: string
        handle: int
        /// "record", "union", "tuple", "list", "array", "seq", "map", "set", "option", "string",
        /// "primitive", "function", "exception", "object", "null", "more".
        kind: string
        /// Element count of a collection, -1 when unknown or not a collection.
        count: int
        /// The value is a collection whose items can be shown as a table.
        tabular: bool
        /// The value is a collection of numbers, of (x, y) pairs of numbers, or a map from
        /// numbers to numbers: it can be drawn as a chart.
        chartable: bool
        /// The value is a picture: a System.Drawing.Image, or the bytes of a PNG, JPEG, GIF or BMP file.
        image: bool
        /// F# code that makes the value again ("Copy as F#"). Null when the value has no such code,
        /// for example a function or an object, and in ExecuteResult.values, which do not need it.
        code: string
        /// The code alone does not fix the type, for example `[]`, `None` or `Ok 1`: a `let` of the
        /// code needs the type.
        codeNeedsType: bool
    }

/// A name in the code and what the compiler knows it to be, for its color.
[<CLIMutable>]
type ColorSpan =
    {
        /// 1-based line in the submitted code.
        line: int
        /// 0-based start and end column on the line.
        startColumn: int
        endColumn: int
        /// The name of the compiler's SemanticClassificationType, for example "Function" or
        /// "ReferenceType".
        kind: string
    }

/// The session's check of the input box: its errors, and the colors of its names.
[<CLIMutable>]
type CheckResult =
    {
        diagnostics: Diagnostic[]
        /// The compiler's colors of the names. Null for very long code.
        colors: ColorSpan[]
    }

[<CLIMutable>]
type ExecuteResult =
    {
        /// Compiled and ran to completion: no error, no exception, not cancelled. Warnings do not count.
        success: bool
        cancelled: bool
        diagnostics: Diagnostic[]
        /// An exception that escaped the code; null otherwise.
        error: ErrorInfo
        /// What F# Interactive prints for the declarations: "val x: int = 42", "type T = ...".
        echo: string
        /// The values the code bound, in order, with "it" for an expression.
        values: ValueInfo[]
        elapsedMilliseconds: float
        workingDirectory: string
        /// The sequence number of the last output notification sent before this result: the
        /// window shows the result after all output up to it.
        outputSequence: int64
        /// The compiler's colors of the code, from a check in the session as it was before the
        /// code ran. Null when there are none (a transcript of an earlier version, very long code).
        colors: ColorSpan[]
    }

[<CLIMutable>]
type TextPosition =
    {
        code: string
        /// 0-based line and column within code.
        line: int
        column: int
    }

[<CLIMutable>]
type CompletionItem =
    {
        label: string
        insertText: string
        /// "method", "property", "field", "event", "type", "interface", "struct", "enum",
        /// "enumMember", "union", "unionCase", "record", "exception", "delegate", "module",
        /// "namespace", "keyword", "variable", "constant", "operator", "typeParameter", "other".
        kind: string
        /// Index into the host's last completion list, for fsi/completionDetail.
        index: int
    }

[<CLIMutable>]
type CompletionList =
    {
        items: CompletionItem[]
        /// Identifies the list completionDetail looks the index up in.
        listId: int
    }

[<CLIMutable>]
type CompletionDetailRequest = { listId: int; index: int }

[<CLIMutable>]
type QuickInfoResult =
    {
        /// The signature lines, as F# code.
        signature: string
        documentation: string
        /// 0-based start and end column of the identifier on the line.
        startColumn: int
        endColumn: int
    }

/// A parameter in the label of a signature.
[<CLIMutable>]
type SignatureParameter =
    {
        name: string
        /// The place of the parameter in the label.
        start: int
        length: int
    }

/// One signature: a method overload, or an F# function with its curried parameters.
[<CLIMutable>]
type SignatureItem =
    {
        /// The signature as F# text, for example "String.Join(separator: string, values: obj array) : string".
        label: string
        documentation: string
        parameters: SignatureParameter[]
    }

/// The signatures of the method or function that the caret is in the arguments of.
[<CLIMutable>]
type SignatureHelpResult =
    {
        signatures: SignatureItem[]
        /// The signature that fits the arguments best, and the parameter at the caret.
        activeSignature: int
        activeParameter: int
        /// 0-based line and column where the arguments start: the signature help closes when the
        /// caret goes before it.
        line: int
        column: int
    }

[<CLIMutable>]
type HandleRequest = { handle: int }

[<CLIMutable>]
type ImageResult =
    {
        /// The picture as a PNG, JPEG, GIF or BMP file.
        data: byte[]
        width: int
        height: int
    }

[<CLIMutable>]
type ChartResult =
    {
        /// The y values, in collection order.
        ys: float[]
        /// The x values for (x, y) pairs and maps; null when the x values are the item indexes.
        xs: float[]
        /// All items of the collection, when known; -1 otherwise.
        total: int
    }

[<CLIMutable>]
type TableResult =
    {
        columns: string[]
        rows: string[][]
        /// All items of the collection, when known; -1 otherwise.
        total: int
    }

[<CLIMutable>]
type OutputNotification =
    {
        /// "out" or "err".
        stream: string
        text: string
        /// 1 for the first notification of the process, then 2, 3, ...
        sequence: int64
    }

[<CLIMutable>]
type InterruptResult = { interrupted: bool }

module Severity =
    [<Literal>]
    let Error = "error"

    [<Literal>]
    let Warning = "warning"

    [<Literal>]
    let Info = "info"
