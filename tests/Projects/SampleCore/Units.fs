namespace SampleCore

open Humanizer

type Length = Metres of float

module Units =
    let describe (Metres m) = $"{m} metres"

    /// "3 points", "1 point": a word from Humanizer.
    let count (n: int) (word: string) = word.ToQuantity n
