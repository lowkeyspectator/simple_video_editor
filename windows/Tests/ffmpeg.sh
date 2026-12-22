#!/bin/bash
# Installs ffmpeg on GitHub's Linux machines. Now and then their package server stops answering, so every try has an end.
for try in 1 2 3; do
  sudo timeout -k 5 60 apt-get update -qq && sudo timeout -k 5 100 apt-get install -y -qq ffmpeg > /dev/null && exit
  echo "try $try failed"
  sudo dpkg --configure -a
done
exit 1
