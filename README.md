# Onyx Recovery · POCO F7

[![Dev](https://github.com/SawaMEN/F7-flash/actions/workflows/dev.yml/badge.svg?branch=main)](https://github.com/SawaMEN/F7-flash/actions/workflows/dev.yml)

Утилита для POCO F7 **25053PC47G (onyx)** под Windows 10/11 x64. Требуется .NET Framework 4.8.

**[Скачать EXE](https://github.com/SawaMEN/F7-flash/releases/download/dev/OnyxRecovery.exe)** · [ZIP с инструкцией](https://github.com/SawaMEN/F7-flash/releases/download/dev/OnyxRecovery-Dev.zip) · [SHA-256](https://github.com/SawaMEN/F7-flash/releases/download/dev/SHA256SUMS.txt) · [Релиз Dev](https://github.com/SawaMEN/F7-flash/releases/tag/dev)

## Диагностика

1. Подключите один телефон и закройте другие программы, занимающие COM-порт.
2. Если Windows видит Qualcomm 9008, начните с «Перезапуск EDL». Удерживайте Громкость − при перезапуске.
3. Для проверки доступа выберите оригинальный пакет через misc.txt, укажите исходный регион и нажмите «Проверить доступ». С версии 1.1.1 эта проверка работает даже при отсутствии или неизвестном содержимом flash_all.bat. Для симуляции и записи сохранена строгая проверка.

**Перед записью прочитайте [инструкцию](README.txt).** Есть риск потери данных. Проверка доступа загружает штатный Firehose в ОЗУ и запрашивает чтение GPT. Возможность чтения не гарантирует разрешения на запись. Программа не обходит сервисную авторизацию.

## Сборка

Каждое обновление main запускает сборку и тесты. После успеха GitHub Actions обновляет один предварительный релиз Dev с тегом dev. Номер запуска и коммит указаны в заголовке программы, журнале, описании релиза и в BUILD.txt внутри ZIP. Для повторной сборки используйте Run workflow на main. Pull request запускает только сборку и тесты.

Для локальной сборки выполните `build.cmd test`. Программа появится в `bin`. Прошивка, драйверы и сторонние инструменты в комплект не входят.
