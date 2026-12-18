# CPU Watch · Privacy / Конфиденциальность

Loginov LLC · CPU Watch 2.4.7 · 2026-12-17

## English

Tasks reads startup entries, service details and physical disk performance counters locally. Disk and network charts use local device names and counters. The optional live traffic table in the portable app reads TCP and UDP transfer sizes and process IDs for up to 60 seconds with Windows permission. It stores no addresses, packet contents or report. Samples on the Disk & network page are cleared when you leave it or hide the window.

When RazerAppEngine has sustained high background CPU and Write activity, CPU Watch can read up to 256 KiB each from the ends of two recent local Synapse lighting-engine logs once a minute to detect repeated BlackWidow V4 Pro wrist rest connection changes. Only the diagnostic conclusion and load are logged. Raw Synapse entries and device IDs are neither saved nor sent. Turning off CPU or disk write alerts or muting RazerAppEngine disables this check.

CPU Watch keeps aggregate per-core utilization and sample durations locally for seven days, with hourly cleanup. An optional five-second core sample uses Windows scheduler events and local thread snapshots to calculate process shares in memory. The collector sends thread IDs and timing totals to the local monitor. CPU Watch does not save or upload this trace. Manual core preferences stay in memory until undone, thread termination or exit.

Clicking **ⓘ** in Diagnostics or choosing **Search Google** in the process menu opens a Google search in your default browser. The query contains the displayed process or service name and generic Windows search terms. CPU Watch leaves out the path, PID and event details. Your browser and Google may retain the query. Selecting a row does not start a search.

CPU Watch monitors local Windows performance. Private commit samples for low-memory detection stay in memory for up to ten minutes. Alerts can include the growth amount and available RAM. It records process names and IDs, times, resource counters, alerts, freeze markers and settings on your device. Diagnostics reads available Windows events, crash reports and text logs you select. These sources can contain personal information such as user names or file paths. Optional portable tools can record start and stop events and traffic volumes by process.

CPU Watch stores available parent process names, IDs and creation times locally alongside process history. To display icons for visible rows, it looks up the executable path and caches icons in memory. Process controls and core optimization also query the executable path. The local event log includes process and worker IDs, preferences and CPU comparisons when balancing is used. Diagnostics also resolves file properties using process details, service registration or a Windows event. CPU Watch does not archive this path or include it in reports. If you copy it, your Windows clipboard settings apply.

The developer receives no automatic telemetry, logs or reports. You do not need an account. Process history is kept for up to 30 days with hourly cleanup granularity. The event log rotates at about 1 MiB with one previous copy. Settings, manually saved reports and network measurements may remain until you delete them. Exit from the tray before clearing the CpuWatch folder under local application data. Windows may redirect packaged app data to its package folder. Separately exported copies and original Windows logs are independent.

Report previews hide process and service names by default. Review the content before copying, saving or sharing. The optional Ollama feature contacts 127.0.0.1:11434 for models and sends the report to that service only when you request analysis. Check your server and model settings before using it. Links to external assistants open their websites without attaching a report. If you share information with another service, its privacy practices apply.

Questions or deletion help: [CPU Watch support](https://github.com/3660722-bit/CPU-Watch/issues). Issues are public. Please omit personal details and raw logs.

## Русский

Раздел «Задачи» читает записи автозагрузки, сведения о службах и счётчики физических дисков на этом ПК. Графики дисков и сети используют локальные имена и счётчики устройств. В переносной версии по запросу и с разрешения Windows таблица трафика получает размеры передач TCP и UDP и PID в течение 60 секунд. Адреса, содержимое пакетов и отчёт из этой таблицы не сохраняются. Замеры на странице «Диск и сеть» очищаются при смене страницы или скрытии окна.

При длительной высокой фоновой нагрузке CPU и Write от RazerAppEngine программа может раз в минуту прочитать до 256 КиБ с конца каждого из двух свежих локальных журналов lighting-engine в Synapse. Проверка выявляет частые изменения состояния подставки BlackWidow V4 Pro. В журнал CPU Watch попадают только вывод и нагрузка. Исходные записи Synapse и идентификаторы устройств не сохраняются и не отправляются. Для отключения проверки выключите предупреждения CPU либо записи на диск или заглушите RazerAppEngine.

Замеры Private Commit для предупреждения о нехватке RAM хранятся в памяти до десяти минут. В предупреждение могут попасть величина роста и объём доступной RAM. CPU Watch хранит на вашем ПК имена и идентификаторы процессов, время событий, показатели нагрузки, предупреждения, метки зависаний и настройки. Диагностика читает доступные события Windows, отчёты о сбоях и выбранные вами текстовые журналы. Они могут содержать персональные сведения, например имена пользователей или пути к файлам. Дополнительные функции переносной версии могут записывать запуски и завершения процессов и объёмы их сетевого трафика.

Вместе с историей на компьютере сохраняются доступные имена, PID и время создания родительских процессов. Для значков видимых строк CPU Watch запрашивает путь к файлу и хранит значки в памяти. Программа также запрашивает путь при открытии меню процесса и оптимизации ядер. При балансировке локальный журнал содержит идентификаторы процессов и потоков, предпочтения ядер и сравнение нагрузки CPU. Для показа свойств файла центр диагностики также использует данные процесса, регистрацию службы или событие Windows. Путь не записывается в историю и не включается в отчёты. При его копировании действуют ваши настройки буфера обмена Windows.

Общая нагрузка отдельных ядер и длительность замеров хранятся локально семь дней с ежечасной очисткой. По запросу программа пять секунд собирает события планировщика Windows и сопоставляет их со списками потоков. Доли процессов вычисляются в памяти. Сборщик передаёт идентификаторы потоков и суммарное время локальному монитору. CPU Watch не сохраняет трассировку и не передаёт её в сеть. Ручные предпочтения ядер хранятся в памяти до отмены, завершения потока или выхода.

Программа не отправляет разработчику телеметрию, журналы или отчёты автоматически. Аккаунт не нужен. История хранится до 30 дней с точностью очистки до часа. При размере журнала около 1 МиБ остаётся одна предыдущая копия. Настройки, сохранённые отчёты и сетевые замеры могут оставаться до удаления. Для очистки завершите программу через трей и удалите папку CpuWatch в локальных данных приложения. Windows может перенаправить данные сборки из магазина в папку пакета. Экспортированные копии и исходные журналы Windows хранятся отдельно.

Имена программ и служб в отчёте по умолчанию скрыты. Перед сохранением, копированием или отправкой проверьте содержимое. По желанию можно получить список моделей Ollama с 127.0.0.1:11434. При запуске анализа отчёт передаётся этому сервису. Проверьте настройки модели и сервера. Ссылки на сторонних помощников открывают сайты без отчёта. Если вы передаёте данные стороннему сервису, действуют его правила конфиденциальности.

Кнопка **ⓘ** в Центре диагностики или команда **Искать в Google** в меню процесса открывает поиск Google в браузере по умолчанию. Запрос содержит имя процесса или службы и общие слова для поиска по Windows. CPU Watch не добавляет путь, PID и подробности события. Браузер и Google могут сохранить запрос. Выбор строки сам по себе поиск не запускает.

[Поддержка CPU Watch](https://github.com/3660722-bit/CPU-Watch/issues). Обращения публичны. Пожалуйста, не публикуйте личные данные и исходные журналы.
