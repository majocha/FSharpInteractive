#r "nuget: Newtonsoft.Json, 13.0.3"

Newtonsoft.Json.JsonConvert.SerializeObject {| Name = "Ada"; Age = 36 |}

#load "Lib.fsx"

Lib.greet "F#"

__SOURCE_DIRECTORY__

async { return 42 } |> Async.RunSynchronously

task { return 1 }

#time "on"

[ 1..1000000 ] |> List.sum

#help
