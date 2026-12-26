# BotPlus RT · Autodesk Revit 2026

**[Скачать / Download BotPlus RT 2.3.20 · EXE](https://github.com/Davud77/bp-revit-tools/releases/download/v2.3.20/BotPlus.RT-2.3.20-Setup.exe)** · [SHA-256](https://github.com/Davud77/bp-revit-tools/releases/download/v2.3.20/SHA256SUMS.txt) · [Release notes](https://github.com/Davud77/bp-revit-tools/releases/tag/v2.3.20)

[Русский](#ru) · [English](#en) · [Скриншоты / Screenshots](#screens) · [LICENSE](LICENSE)

![Лента BotPlus RT в Revit / BotPlus RT ribbon](docs/assets/botplus-rt-ribbon.png)

<a id="ru"></a>
## Русский

BotPlus RT объединяет перенос моделей Archicad, работу с инженерными сетями, расчёты ОВ и ЭОМ и оформление документации на одной вкладке Revit. Через локальный мост MCP можно подключить AI-клиента для чтения модели и выполнения команд.

**Условия доступа.** Исходный код открыт для ознакомления. Для использования требуется предварительное письменное разрешение [Davud77](https://github.com/Davud77) по [почте](mailto:77davud77@gmail.com) или в [Telegram](https://t.me/localdisk_d). У компонентов [MCP](modules/codex-mcp/LICENSE) и [Tapir](installer/tapir/LICENSE) есть отдельные лицензии.

### Установка и первый запуск

1. На Windows x64 с Revit 2026 закройте Revit и запустите `BotPlus.RT-<версия>-Setup.exe` из [Releases](https://github.com/Davud77/bp-revit-tools/releases).
2. Откройте **BotPlus RT → Настройки → Модули**, выберите модули и перезапустите Revit. Введите часть названия в **Поиск команд** или выберите раздел на ленте.
3. Для PLN откройте проект в Archicad с Tapir (в поставке Tapir 1.8.0 для Archicad 25–30). Для 3D нужен браузер с WebGL. Three.js встроен в HTML, поэтому просмотр работает без интернета.

### Новое в [BotPlus RT 2.3.20](https://github.com/Davud77/bp-revit-tools/releases/tag/v2.3.20)

- **Виды → Менеджер видов** позволяет найти, открыть, переименовать и дублировать виды. В [фильтре систем](USAGE.md#фильтр-систем-на-планах-и-в-3d) можно восстановить скрытые сети и подогнать границы 3D-вида по выбранным системам.
- **На листе** выделите несколько видовых экранов с Ctrl и запустите авторасстановку или нормализацию марок. Команда **Заголовок сверху** центрирует заголовок на 5 мм выше экрана.
- **Плавающая панель** объединяет команды вида и ЭОМ. Кнопка **Свободный текст** размещает марку из активного проекта.
- **Горячие клавиши** поддерживают последовательности с пробелом, например D → Пробел. Их можно сохранить в JSON или XML Revit.

### Листы и марки

Команды **Листы** и **Марки** находятся в разделе **Основная**. На снимке выше показана лента сборки 2.3.8.

| Панель | Что можно сделать |
| --- | --- |
| Листы · Менеджер листов | Просматривать, создавать, дублировать, переименовывать и перенумеровывать листы. Проверять совпадения номеров перед записью. |
| Листы · Штамп | Заполнять основную надпись по форме 3 на одном листе или сразу на группе. Указывать должности, фамилии и даты, проверять количество листов в комплекте. |
| Листы · Экспорт листов | Выбрать листы, настроить порядок по коллекциям, разделам, основным надписям и номерам. Экспортировать в отдельные PDF или общий PDF, а также в DWG, DXF, DWF и DWFx. |
| Марки · Авторасстановка | Задать правила в профиле и расставить марки на активном виде или на нескольких видах из диспетчера проекта. |
| Марки · Нормализация | Подогнать длину полок под текст и выровнять перегибы выносок у выделенных марок или на выбранных видах. Компактное размещение включается отдельно. |

Для аксонометрии вентиляции профиль ОВ использует `ADSK_Марка` у кровельного оборудования. Для многострочных марок воздуховодов длина полки зависит от самой длинной строки. Исправлено восстановление цвета вкладок при переключении видов.

### Остальные команды и ограничения

| Панель | Возможности |
| --- | --- |
| BotPlus | Поиск по названию и описанию запускает команды включённых модулей. Закрепляйте избранное, меняйте тему, открывайте чат поддержки и проверяйте обновления с контролем SHA-256. ВК и СС пока пусты. |
| [Горячие клавиши](USAGE.md#горячие-клавиши) | Назначение сочетаний с русскими буквами командам Revit и BotPlus RT, включая контекстные. Поиск по имени, пути и сочетанию, проверка конфликтов, импорт и экспорт JSON и XML Revit. |
| Выделение | При выборе нескольких элементов под лентой появляются фильтры по категориям, семействам, типам систем и размерам. Счётчики учитывают остальные фильтры. |
| [MCP](modules/codex-mcp/CODE-MODE.md) | Подключение и восстановление связи с AI-клиентом. Чтение выделения, геометрии, параметров, помещений, материалов, семейств и документации. Локальные снимки проекта и помещений. |
| [MCP API](modules/codex-mcp/server/src) | Планирование и применение изменений параметров, уровней, осей, стен, перекрытий, потолков, крыш, балок, помещений, экземпляров семейств и инженерных сетей. Виды, графика, аннотации, листы, ресурсы и удаление элементов. |
| [Ac2Revit](modules/ac2revit/README.md) | Экспорт открытого PLN через Tapir. JSON передаёт параметры и геометрию, IFC сохраняет отдельный файл, JSON + IFC добавляет тела IFC. Можно запустить перенос целиком или собрать последний экспорт в новом либо текущем RVT. |
| Ac2Revit · JSON | Запуск экспорта с рабочего стола до открытия Revit. Выбор комбинации слоёв Archicad или всех слоёв. Выбор категорий с автоматическим включением основ и границ, Mesh → топотело, перенос цветов и штриховок. Проверка manifest.json и pipeline.json, импорт JSON, возобновление сеанса, папка обмена и отчёты по GUID. |
| [ИОС · MEP](docs/MEP-SYSTEMS.md) | Апдейтер формирует наименования и количества по правилам категории и типа с учётом запаса, единиц и округления. Пересчёт вручную или при создании и изменении элементов. |
| ИОС · MEP | Соединение коннекторов и прямых участков, подключение диффузоров, разъединение и отключение веток. Выравнивание по оси, высоте и вертикали, параллельные трассы с шагом между осями или гранями. Поворот вокруг коннектора, по кривой и установка лотка на ребро. |
| ИОС · MEP | Назначение типа и толщины изоляции существующим и новым трубам по системам. Настройка имён систем. Для Т4 и её ветвей используются значения изоляции Т3, если нет своих. Удаление изоляции по категории для труб, фитингов и арматуры с предварительным подсчётом. Нумерация стояков по плану или перенос номера одного сегмента на весь стояк. |
| [Отверстия · Openings](docs/OPENINGS.md) | Поиск пересечений в проекте и связях с учётом изоляции, запаса, округления и объединения. Из выбранных проходов через прямые стены и горизонтальные перекрытия создаются задания. Коллизии между сетями выводятся отдельно. |
| Отверстия · Openings | Ручные круглые и прямоугольные задания, копирование по уровням, объединение, шахты, 3D и цветовые статусы. Реестр RVT, история, согласование ИОС, АР и КР, обмен JSON или через связь. После согласования можно выполнить или снять вырезы. |
| Семейства · База УГО | Поиск и фильтрация семейств проекта и библиотеки по разделам. Загрузка RFA и размещение типов на плане перетаскиванием. |
| [Марки · Tags](docs/ANNOTATIONS.md) | Сопоставление типа, выноски и положения по эталону. Копирование марок на оборудование с пропуском повторов того же типа. |
| [Спецификации · Schedules](docs/SCHEDULE-NUMBERING.md) | Нумерация всех или выбранных строк с заданного числа в текстовый или целочисленный параметр экземпляра. У сгруппированной строки общий номер. Доступны сортировка и очистка параметра только в выделенных строках. |
| Спецификации · Сумма параметров | Суммирование значений экземпляров и типов по выделению с пересчётом единиц, коэффициентом, округлением и копированием результата. |
| [Виды · Views](docs/VIEWS.md) | Открытие видов из видовых экранов, разрезов, фасадов и выносок в отдельных вкладках. Настройка уровней и смещений четырёх плоскостей секущего диапазона с предпросмотром и отменой. |
| [Копирование · Copy](src/BotPlus.RT/CopyCommands.cs) | Перенос элементов из экземпляра связи или другого открытого проекта по категориям или по выбору. Для связей по умолчанию включён мониторинг. |
| Виды · Вкладки | Группировка по документам, несколько рядов, сортировка и окраска по имени и типу вида. Из контекстного меню можно перейти к листу или открыть настройки видимости и графики. |
| [ОВ · Heating](modules/ov/README.md) | Сведения о здании, климате, этажах и помещениях. Библиотека материалов и ограждений проекта и связей, включая полы по грунту, окна и двери. [Расчёт теплопотерь Poteri](modules/ov/docs/POTERI.md). **Этот раздел разработан при помощи [OOXGN-OOX](https://github.com/OOXGN-OOX).** |
| ОВ · Тёплый пол | На плане этажа или инженерном плане выберите помещение или прямоугольную зону. Задайте тип трубы, диаметр, шаг, отступ и смещение по высоте. Команда создаёт редактируемый контур из труб и отводов. |
| ОВ · 3D | Экспорт building.json и HTML. Просмотр по этажам, окраска по нагрузке, площади или объёму, карточки помещений, итоги и журнал. Печать в PDF и выгрузка расчёта JSON. |
| ОВ · Radiators | Настройка температурного графика, нагрузок, правил размещения и собственного каталога. Ручное сопоставление строк PDF, предварительный подбор в 3D, сохранение в RVT и экспорт JSON/CSV. |
| [ЭОМ · Electrical](docs/EOM.md) | Настройки норм, напряжений, падения напряжения, запаса кабеля и маркировки. База кабелей, защит, лотков, светильников и прототипов помещений с импортом из nanoCAD. |
| ЭОМ · Lighting | Расчёт по коэффициенту использования для помещений проекта и архитектурных связей, сравнение светильников, расстановка сеткой, точечный расчёт прямого света по IES Type C без отражений и теней. Карта, изолюксы, сетка на плане, PNG и CSV. |
| ЭОМ · Routing | Лотки, короба, гофра и трубы, обозначения проводок на плане. Менеджер щитов и подключение, дерево электротехнической модели, нагрузки и токи КЗ, подбор защит и сечений. |
| ЭОМ · Checks | Индикаторы статуса, мастер проверок, однолинейная схема и кабельный журнал. В тестовой версии часть функций реализована частично. Кнопки ЭОМ «Спецификация» и «Отчёты» пока показывают описание. |

**MCP.** Подключите `bp_revit_ai` через панель MCP. Проверьте `revit_ping` и `get_project_info`. Для поиска и вызова команд используйте `search_tools → describe_tools → execute_code`. Перед записью проверьте результат `preview_*` и передайте `planId` в соответствующий `apply_*`. План действует 10 минут или до изменения документа. Автоподтверждение отключает запрос в Revit. Несколько команд не образуют общую транзакцию.

[Установка и удаление](docs/INSTALLATION.md) · [Руководство](USAGE.md) · [Проверки](docs/VALIDATION.md) · [Планы](ROADMAP.md)

<a id="en"></a>
## English

BotPlus RT brings Archicad transfer, MEP modeling, heating and electrical calculations, and drawing documentation into one Revit ribbon tab. A local MCP bridge lets an AI client inspect projects and run Revit commands.

**Access terms.** Source is available for reference only. Request prior written permission from [Davud77](https://github.com/Davud77) by [email](mailto:77davud77@gmail.com) or [Telegram](https://t.me/localdisk_d) before use. See the separate licenses for [MCP](modules/codex-mcp/LICENSE) and [Tapir](installer/tapir/LICENSE).

### Installation and first launch

1. On Windows x64 with Revit 2026, close Revit and run `BotPlus.RT-<version>-Setup.exe` from [Releases](https://github.com/Davud77/bp-revit-tools/releases).
2. Open **BotPlus RT → Настройки → Модули** (Settings → Modules), select modules and restart Revit. Search by command name or pick a discipline on the ribbon.
3. For PLN transfer, open the project in Archicad with Tapir. Setup includes Tapir 1.8.0 for Archicad 25–30. The HTML viewer embeds Three.js and works offline in a WebGL browser.

### New in [BotPlus RT 2.3.20](https://github.com/Davud77/bp-revit-tools/releases/tag/v2.3.20)

- **View Manager** lets you find, open, rename and duplicate views. Use the [system filter](USAGE.md#фильтр-систем-на-планах-и-в-3d) to restore hidden networks or fit a 3D section box to the selected systems.
- **On sheets**, Ctrl-select multiple viewports to place or normalize tags across their views. **Title Above** centers the title 5 mm above the viewport.
- **The floating toolbar** combines view and electrical tools. **Free Text** places a tag from the active project.
- **Keyboard shortcuts** support sequences such as D → Space, including JSON and Revit XML exchange.

### Sheets and tags

Find **Sheets** and **Tags** in the **Основная** (Main) section. The screenshot above shows the ribbon in build 2.3.8.

| Panel | Features |
| --- | --- |
| Sheets · Sheet manager | Preview, create, duplicate, rename and renumber sheets. Check for duplicate numbers before applying changes. |
| Sheets · Title blocks | Fill in Form 3 title blocks individually or in groups. Enter roles, names and dates and review the sheet count for a set. |
| Sheets · Export | Order sheets by collection, discipline, title block and number. Export separate PDFs or a combined PDF, or choose DWG, DXF, DWF or DWFx. |
| Tags · Automatic placement | Apply profile rules to the active view or multiple views selected in the Project Browser. |
| Tags · Normalization | Fit leader shoulders to text and align leader elbows for selected tags or entire views. Compact placement is optional. |

The ventilation axonometric profile reads `ADSK_Марка` for rooftop equipment. The longest line determines the shoulder length for multiline duct tags. View tabs now restore their colors when switching views.

### Other commands and limitations

| Panel | Features |
| --- | --- |
| BotPlus | Search enabled commands by name or description, launch them, pin favorites, switch themes, open support chat and verify update downloads with SHA-256. The plumbing and low-current tabs are empty. |
| [Keyboard shortcuts](USAGE.md#горячие-клавиши) | Assign Cyrillic shortcuts to Revit and BotPlus RT commands, including contextual commands. Search by name, path or shortcut, check conflicts and exchange JSON or Revit XML files. |
| Selection | Filter multiple selected elements by category, family, system type and size below the ribbon. Counts reflect the other active filters. |
| [MCP](modules/codex-mcp/CODE-MODE.md) | Connect or reconnect an AI client. Inspect selections, geometry, properties, rooms, material quantities, families and documentation. Store local project and room snapshots. |
| [MCP API](modules/codex-mcp/server/src) | Preview and apply edits to parameters, levels, grids, walls, floors, ceilings, roofs, beams, rooms, family instances and MEP systems. Tools also cover views, graphics, annotations, sheets, resources and element deletion. |
| [Ac2Revit](modules/ac2revit/README.md) | Export an open PLN through Tapir. JSON carries parameters and geometry, IFC produces a standalone file, and JSON + IFC adds IFC solids. Run the full transfer or build the latest export in a new or active RVT. |
| Ac2Revit · JSON | Start an export from the desktop panel before opening Revit. Choose an Archicad layer combination or all layers. Select categories with automatic host and boundary inclusion, convert meshes to toposolids and transfer colors and fills. Validate manifest.json or pipeline.json, import JSON, resume sessions and inspect exchange files and GUID logs. |
| [ИОС · MEP](docs/MEP-SYSTEMS.md) | Build names and quantities from category and type rules with allowances, units and rounding. Recalculate on demand or when elements are created or edited. |
| ИОС · MEP | Join connectors and straight runs, connect diffusers and disconnect fittings or branches. Align axes, elevations and vertical runs. Route parallel runs by centerline or face spacing. Rotate about a connector, follow a curve or turn a tray on edge. |
| ИОС · MEP | Apply insulation types and thicknesses by system to existing and new pipes. T4 and its branches inherit T3 insulation defaults unless overridden. Configure system names and review counts before removing insulation by category from pipes, fittings or accessories. Number risers in plan order or propagate a segment number throughout the riser. |
| [Отверстия · Openings](docs/OPENINGS.md) | Find clashes in the host and links with insulation, clearance, rounding and merging rules. Create requests for selected penetrations through straight walls and horizontal slabs. Review clashes between services separately. |
| Отверстия · Openings | Create round or rectangular requests manually, copy across levels, merge, group into shafts and inspect color-coded status in 3D. Track revisions and MEP, architectural and structural approvals in RVT. Exchange via JSON or links. Create or remove approved cuts. |
| Families · Symbol library | Search project and library families, filter by discipline, load RFA files and drag types onto a plan to place them. |
| [Марки · Tags](docs/ANNOTATIONS.md) | Match tag type, leader and relative position to a reference tag. Tag selected equipment while skipping existing tags of the same type. |
| [Спецификации · Schedules](docs/SCHEDULE-NUMBERING.md) | Number all or selected rows from a chosen start value in a text or integer instance parameter. Grouped elements share the row number. Sort rows or clear the parameter for selected rows only. |
| Schedules · Parameter totals | Sum instance and type values across a selection, convert units, apply a factor, round and copy the result. |
| [Виды · Views](docs/VIEWS.md) | Open views from viewports, sections, elevations and callouts in separate tabs. Preview, accept or cancel changes to levels and offsets for all four plan view range planes. |
| [Копирование · Copy](src/BotPlus.RT/CopyCommands.cs) | Copy elements by category or selection from a link instance or another open project. Monitoring is enabled by default for links. |
| Views · Tabs | Group tabs by document, arrange multiple rows, sort and color by view name and type. Use the context menu to jump to sheets or open Visibility/Graphics. |
| [ОВ · Heating](modules/ov/README.md) | Set building, climate, floor and room conditions. Review materials and envelope types in the host and links, including ground floors, windows and doors. [Calculate heat losses with Poteri](modules/ov/docs/POTERI.md). **This section was developed with help from [OOXGN-OOX](https://github.com/OOXGN-OOX).** |
| ОВ · Underfloor heating | Select a room or rectangular area on a floor or engineering plan. Set pipe type, diameter, spacing, edge clearance and vertical offset to create an editable loop of pipes and elbows. |
| ОВ · 3D | Export building.json and HTML. Isolate floors, color by load, area or volume, inspect room details, totals and logs, print to PDF and save calculation JSON. |
| ОВ · Radiators | Set supply and return temperatures, loads, placement rules and custom products. Match PDF rows manually, preview radiator selection in 3D, save to RVT and export JSON or CSV. |
| [ЭОМ · Electrical](docs/EOM.md) | Configure standards, voltages, voltage drop, cable allowance and labels. Manage cables, protective devices, trays, luminaires and room prototypes with nanoCAD prototype import. |
| ЭОМ · Lighting | Compare luminaires and estimate counts by utilization factor for rooms in the host and linked models, place fixtures on a grid and calculate direct light from Type C IES files without reflections or shadows. Export maps, isolux lines and plan grids, PNG and CSV. |
| ЭОМ · Routing | Work with trays, trunking, flexible and rigid conduits and plan wiring symbols. Manage panels and connections, browse the electrical model tree, calculate loads and fault currents and select protection and cable sizes. |
| ЭОМ · Checks | Review status indicators, run checks and produce a single-line diagram and cable log. Several electrical features are partial in this test version. Electrical Specification and Reports are placeholders. |

**MCP.** Connect `bp_revit_ai` from the MCP panel. Check `revit_ping` and `get_project_info`. Discover and run tools with `search_tools → describe_tools → execute_code`. Review each `preview_*` result before passing its `planId` to the matching `apply_*`. Plans expire after ten minutes or a document change. Auto-confirm skips the Revit prompt. A sequence of calls is not a single transaction.

[Installation](docs/INSTALLATION.md) · [User guide](USAGE.md) · [Validation](docs/VALIDATION.md) · [Roadmap](ROADMAP.md) (in Russian)

<a id="screens"></a>
## Скриншоты / Screenshots

Интерфейс ОВ без подключённой модели Revit. / Heating viewer with no Revit model connected.

**Настройки подбора радиаторов / Radiator selection settings**

![Температурный график и правила размещения / Temperatures and placement rules](docs/assets/radiators.png)

**Собственный прибор в каталоге / Custom catalog entry**

![Параметры прибора в тёмной теме / Custom heater parameters in dark mode](docs/assets/catalog.png)

## Сборка / Build

Для разработчиков с разрешением автора. / For developers with written permission.

- Windows x64 · Revit 2026 API · .NET 8 · [SDK](global.json) · Node.js · pnpm · [CPython 3.12 x64](modules/ac2revit/requirements.txt)
- Шаблоны установщика / [Installer templates](installer/project-templates.json) → `Входные данные/Шаблоны`
- Результаты / EXE, source archive, SHA-256 → `Выходные данные/Установщики`

```powershell
.\build.ps1
.\scripts\test.ps1 -BuildPython 'D:\build-env\Scripts\python.exe'
.\build-installer.ps1 -BuildPython 'D:\build-env\Scripts\python.exe'
```

[Архитектура / Architecture](docs/ARCHITECTURE.md) · [Данные / Data locations](docs/DATA-LOCATIONS.md) · [Происхождение модулей / Module origins](docs/MIGRATION.md)
