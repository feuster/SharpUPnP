@echo off
rem Pushes the commits and the tag v<VERSION>; the tag makes release.yml build the release.
setlocal
cd /d "%~dp0"
set "VERSION_NUMBER="
set /p VERSION_NUMBER=<VERSION
if not defined VERSION_NUMBER (
  echo The VERSION file is missing or empty.
  exit /b 1
)

git push || exit /b 1
git tag v%VERSION_NUMBER% || exit /b 1
git push origin v%VERSION_NUMBER% || exit /b 1
echo Pushed v%VERSION_NUMBER%.
