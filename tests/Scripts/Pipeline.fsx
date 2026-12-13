// Send line 4, then each step with Alt+' (Send Line): a step continues the last result.

[ 1..10 ]
|> List.map (fun x -> x * x)
|> List.filter (fun x -> x % 2 = 0)
|> List.sum
