# Sourced by the build scripts: joltc at $JOLTC_COMMIT and Jolt Physics at $JOLT_TAG, into $WORK.
if [ ! -d "$WORK/joltc/.git" ]; then git init -q "$WORK/joltc"; git -C "$WORK/joltc" remote add origin https://github.com/amerkoleci/joltc.git; fi
if [ "$(git -C "$WORK/joltc" rev-parse -q --verify HEAD 2>/dev/null)" != "$JOLTC_COMMIT" ]; then
  git -C "$WORK/joltc" fetch -q --depth 1 origin "$JOLTC_COMMIT" && git -C "$WORK/joltc" checkout -q FETCH_HEAD
fi
if [ ! -d "$WORK/JoltPhysics/.git" ]; then
  git clone -q --depth 1 --branch "$JOLT_TAG" https://github.com/jrouwe/JoltPhysics.git "$WORK/JoltPhysics"
fi
