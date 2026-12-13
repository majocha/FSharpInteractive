namespace SampleLib

open Newtonsoft.Json

type Point = { X: float; Y: float }

module Geometry =
    let distance a b = sqrt ((a.X - b.X) ** 2.0 + (a.Y - b.Y) ** 2.0)

    let toJson (p: Point) = JsonConvert.SerializeObject p

    /// The length of a path through the points, as a SampleCore type.
    let pathLength (points: Point list) =
        points |> List.pairwise |> List.sumBy (fun (a, b) -> distance a b) |> SampleCore.Metres

    /// n + 1 points on the unit circle, as (x, y) pairs.
    let circle n =
        [ for i in 0..n ->
              let t = 2.0 * System.Math.PI * float i / float n
              cos t, sin t ]
