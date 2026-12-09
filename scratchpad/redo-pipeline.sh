#!/bin/bash
set -e
cd /c/GoPing/GoPing

mv goping wisp
cd wisp
mv GoPing.sln Wisp.sln
mv GoPing.Messenger Wisp.Messenger
mv Wisp.Messenger/GoPing.Messenger.csproj Wisp.Messenger/Wisp.Messenger.csproj
mv installer/GoPing.iss installer/Wisp.iss
rm installer/Resources/goping.ico
cd server/src/main/java/com && mv goping wisp && cd /c/GoPing/GoPing/wisp
cd server/src/test/java/com && mv goping wisp && cd /c/GoPing/GoPing/wisp
mv server/src/main/java/com/wisp/GoPingApplication.java server/src/main/java/com/wisp/WispApplication.java
mv server/src/main/resources/db/migration/V2__goping_auth.sql server/src/main/resources/db/migration/V2__wisp_auth.sql
cd /c/GoPing/GoPing

find wisp docs -type f \( -name "*.cs" -o -name "*.axaml" -o -name "*.csproj" -o -name "*.sln" -o -name "*.ts" -o -name "*.tsx" -o -name "*.java" -o -name "*.json" -o -name "*.html" -o -name "*.md" -o -name "*.iss" -o -name "*.ps1" -o -name "*.cmd" -o -name "*.xml" -o -name "*.properties" -o -name "*.yml" -o -name "*.css" -o -name "*.sql" -o -name "*.txt" -o -name "*.manifest" -o -name "*.example" -o -name "*.conf" \) -o -name ".gitignore" -o -name "mvnw" -o -name "mvnw.cmd" -o -name "pom.xml" | sort > /tmp/files.txt
while IFS= read -r f; do
  sed -i 's/GoPing/Wisp/g; s/GOPING/WISP/g; s/goping/wisp/g; s/Goping/Wisp/g' "$f"
done < /tmp/files.txt
sed -i 's/GoPing/Wisp/g; s/GOPING/WISP/g; s/goping/wisp/g; s/Goping/Wisp/g' wisp/server/.env.example wisp/Wisp.Messenger/Assets/call/call.js README.md .gitignore

cp scratchpad/icon-tool/out/app-icon.ico wisp/Wisp.Messenger/Assets/app-icon.ico
cp scratchpad/icon-tool/out/favicon.ico scratchpad/icon-tool/out/icon-192.png scratchpad/icon-tool/out/icon-512.png wisp/web/public/
cp scratchpad/icon-tool/out/icon-180.png wisp/web/public/apple-touch-icon.png
cp scratchpad/icon-tool/out/wisp-icon-transparent.png wisp/web/public/logo.png
cp scratchpad/icon-tool/out/app-icon.ico wisp/installer/Resources/wisp.ico
cp scratchpad/icon-tool/out/wizard-image.bmp wisp/installer/Resources/wizard-image.bmp
cp scratchpad/icon-tool/out/wizard-small.bmp wisp/installer/Resources/wizard-small-image.bmp

node scratchpad/strip-comments.mjs wisp
cp scratchpad/keep-env wisp/server/.env

echo RENAMED-OK
