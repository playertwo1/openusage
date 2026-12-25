#!/usr/bin/env bash
set -euo pipefail

run_companion=0
run_mobile=0
run_shared_ui=0

for path in "$@"; do
  case "$path" in
    Android/*)
      run_companion=1
      ;;
    AndroidStandalone/*)
      run_mobile=1
      ;;
    AndroidSharedUI/*)
      run_shared_ui=1
      ;;
    AndroidBuildLogic/*)
      run_companion=1
      run_mobile=1
      ;;
  esac
done

if [ "$run_companion" -eq 1 ]; then
  tasks=(:app:spotlessCheck)
  if [ "$run_shared_ui" -eq 1 ]; then
    tasks+=(:AndroidSharedUI:spotlessCheck)
    run_shared_ui=0
  fi
  (cd Android && ./gradlew --no-daemon "${tasks[@]}")
fi

if [ "$run_mobile" -eq 1 ]; then
  tasks=(:core:spotlessCheck :app:spotlessCheck)
  if [ "$run_shared_ui" -eq 1 ]; then
    tasks+=(:AndroidSharedUI:spotlessCheck)
    run_shared_ui=0
  fi
  (cd AndroidStandalone && ./gradlew --no-daemon "${tasks[@]}")
fi

if [ "$run_shared_ui" -eq 1 ]; then
  (cd Android && ./gradlew --no-daemon :AndroidSharedUI:spotlessCheck)
fi
