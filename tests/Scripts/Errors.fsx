// An exception two calls deep: the window links to each line.
let divide a b = a / b
let average (xs: int list) = divide (List.sum xs) xs.Length

average []
