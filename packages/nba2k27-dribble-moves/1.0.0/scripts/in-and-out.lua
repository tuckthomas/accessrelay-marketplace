-- In and out: push up and release quickly.
output.axis("RightX", 0)
output.axis("RightY", 100)
wait(tuning.get("flick-ms"))
output.clear()
