// A script with cells: each // %% line starts a cell.
let greeting = "Hello"

// %% Numbers
let numbers = [ 1..10 ]
let total = numbers |> List.sum

// %% Squares
let squares = numbers |> List.map (fun n -> n * n)
squares |> List.sum

// %% [markdown]
// A cell of comments has nothing to run.

// %% Message
printfn "%s, the total is %d" greeting total
