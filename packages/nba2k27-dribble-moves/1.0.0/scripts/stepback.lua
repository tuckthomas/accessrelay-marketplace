-- Stepback: flick down while driving. Keep steering with the left stick.
output.axis("RightX", 0)
output.axis("RightY", -100)
wait(tuning.get("flick-ms"))
output.clear()
