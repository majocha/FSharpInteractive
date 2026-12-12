// A test script for F# Interactive (Modern)
let xs = [ 1..10 ]

type Person = { Name: string; Age: int }

let people =
    [ { Name = "Ada"; Age = 36 }
      { Name = "Alan"; Age = 41 }
      { Name = "Grace"; Age = 45 } ]

let total = xs |> List.sum

printfn "Hello from the script: %d" total

let rec fib n = if n < 2 then n else fib (n - 1) + fib (n - 2)

fib 20

let broken = undefinedValue + 1

let boom () : int = failwith "boom"
boom ()
