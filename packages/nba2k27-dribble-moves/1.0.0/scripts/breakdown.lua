-- Breakdown: hold the right trigger, push up and release quickly.
output.axis("RightTrigger", 100)
output.axis("RightX", 0)
wait(40)
output.axis("RightY", 100)
wait(tuning.get("flick-ms"))
output.clear()
