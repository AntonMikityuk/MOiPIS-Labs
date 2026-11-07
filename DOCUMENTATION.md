# Документация TaskTracker.ProcessEngine

## Обзор

TaskTracker.ProcessEngine — это движок процессов для трекера задач, написанный на C#. Он управляет жизненным циклом объектов (задач, багов, фич): запуск процесса над объектом, выполнение действий, переходы между состояниями и ведение журнала (audit log) в формате JSON/JSONL.

Ключевая идея — паттерн **Type Object**: классы объектов (`task`, `bug`, `feature`) не являются C#-классами, а описываются данными в YAML. Определение класса содержит набор параметров (тип, min/max, default). Классы поддерживают **наследование**: потомок получает параметры родителя, может переопределить границы `min`/`max`, но не тип, и добавить собственные параметры.

**Объекты** загружаются из конфигурационного файла `objects.yaml`. При загрузке применяются значения по умолчанию из определения класса (явный `null` не заменяется) и приведение типов (`CoerceValue`).

**Шаблон процесса** (также YAML) определяет жизненный цикл объектов класса: состояния, действия, предикаты и переходы. Шаблон привязывается строго к указанному классу (без наследования шаблонов). **Ролевая модель доступа** задаёт, какие пользователи могут создавать объекты и выполнять действия в каждом состоянии. Условия переходов записываются в **дизъюнктивной нормальной форме (ДНФ)** через предикаты, что позволяет описывать ветвление процесса при одном и том же действии.

Команды движка — `start(user, object)` и `action(user, object, action)`. Каждая команда (успех, отказ, ошибка) записывается в **аудит-журнал** через интерфейс `IAuditLog`.

Дополнительно реализован **сервис-конечный автомат** (`StateMachineService`) с очередью сообщений. В отличие от `ProcessEngine` (который управляет внешними объектами по YAML-шаблонам), `StateMachineService` — это сам автомат: он хранит своё текущее состояние, принимает сообщения в очередь (FIFO) и обрабатывает их, вызывая обработчики событий и выполняя переходы. Состояния, переходы и обработчики добавляются динамически в рантайме.

---

## Модели данных (Models/)

Модели — это DTO-классы, в которые десериализуются YAML-файлы.

### ParameterType (enum)

Тип значения параметра.

| Значение | Описание |
|----------|----------|
| `Integer` | Целое число (допустимы `int`, `long`, `short`, `byte`) |
| `Decimal` | Десятичное число (допустимы `int`, `long`, `short`, `byte`, `float`, `double`, `decimal`) |
| `String` | Строка |

### ParameterDefinition

Определение параметра класса объекта.

| Поле | Тип | Описание |
|------|-----|----------|
| `Id` | `string` | Уникальный идентификатор параметра |
| `Title` | `string` | Отображаемое название |
| `Type` | `ParameterType` | Тип значения |
| `Min` | `decimal?` | Минимально допустимое значение; `null` — без ограничения |
| `Max` | `decimal?` | Максимально допустимое значение; `null` — без ограничения |
| `Default` | `object?` | Значение по умолчанию; подставляется при отсутствии поля в объекте; явный `null` не заменяется |

### ObjectClassDefinition

Определение класса объекта с поддержкой наследования.

| Поле | Тип | Описание |
|------|-----|----------|
| `Id` | `string` | Уникальный идентификатор класса |
| `Title` | `string` | Отображаемое название |
| `Parent` | `string?` | Идентификатор родительского класса; `null` — корневой класс |
| `Parameters` | `List<ParameterDefinition>` | Собственные параметры класса (могут переопределять `min`/`max` родителя) |

### ClassesFile

Корневой элемент YAML-файла с классами.

| Поле | Тип | Описание |
|------|-----|----------|
| `Classes` | `List<ObjectClassDefinition>` | Список всех определений классов |

### RoleDefinition

Определение роли.

| Поле | Тип | Описание |
|------|-----|----------|
| `Id` | `string` | Идентификатор роли |
| `Title` | `string` | Отображаемое название |

### UserDefinition

Определение пользователя.

| Поле | Тип | Описание |
|------|-----|----------|
| `Id` | `string` | Идентификатор пользователя |
| `Name` | `string` | Имя пользователя |
| `Roles` | `List<string>` | Список идентификаторов ролей пользователя |

### UsersFile

Корневой элемент YAML-файла с ролями и пользователями.

| Поле | Тип | Описание |
|------|-----|----------|
| `Roles` | `List<RoleDefinition>` | Список ролей |
| `Users` | `List<UserDefinition>` | Список пользователей |

### ActionDefinition

Определение действия, которое можно выполнить над объектом.

| Поле | Тип | Описание |
|------|-----|----------|
| `Id` | `string` | Идентификатор действия |
| `Title` | `string` | Отображаемое название |

### PredicateDefinition

Определение предиката — условия на параметр объекта **или** на принадлежность объекта к классу.

| Поле | Тип | Описание |
|------|-----|----------|
| `Id` | `string` | Идентификатор предиката |
| `Parameter` | `string?` | Id проверяемого параметра; `null` для предикатов класса |
| `Operator` | `string?` | Оператор: `=`, `!=`, `<`, `<=`, `>`, `>=`, `filled`, `in_range` |
| `Value` | `object?` | Значение для сравнения; `null` для `filled` и `in_range` |
| `Class` | `string?` | Id класса для предиката принадлежности; `null` для предикатов параметра. YAML-алиас: `class` |

### TransitionDefinition

Определение перехода между состояниями.

| Поле | Тип | Описание |
|------|-----|----------|
| `From` | `string` | Исходное состояние (YAML-алиас: `from`) |
| `Action` | `string` | Действие, вызывающее переход |
| `To` | `string` | Целевое состояние |
| `Condition` | `List<List<string>>?` | Условие в ДНФ: внешний список — дизъюнкция (ИЛИ), внутренний — конъюнкция (И). `null` — переход безусловный |

### StateDefinition

Определение состояния жизненного цикла.

| Поле | Тип | Описание |
|------|-----|----------|
| `Id` | `string` | Идентификатор состояния |
| `Title` | `string` | Отображаемое название |
| `Initial` | `bool` | Начальное состояние |
| `Final` | `bool` | Конечное состояние (из него нельзя перейти) |
| `Roles` | `List<string>` | Роли, которым разрешены действия в этом состоянии |

### ObjectDefinition

Определение готового объекта из конфигурации (`objects.yaml`).

| Поле | Тип | Описание |
|------|-----|----------|
| `Id` | `string` | Идентификатор объекта |
| `Class` | `string` | Идентификатор класса объекта (YAML-алиас: `class`) |
| `Values` | `Dictionary<string, object?>?` | Значения параметров; `null` если не указаны |

### ObjectsFile

Корневой элемент YAML-файла с объектами.

| Поле | Тип | Описание |
|------|-----|----------|
| `Objects` | `List<ObjectDefinition>` | Список готовых объектов |

### ProcessTemplateDefinition

Шаблон процесса — полное описание жизненного цикла для класса объектов.

| Поле | Тип | Описание |
|------|-----|----------|
| `Process` | `string` | Идентификатор процесса |
| `Title` | `string` | Название процесса |
| `Class` | `string` | Класс объектов, для которого действует шаблон (YAML-алиас: `class`) |
| `CreateRoles` | `List<string>` | Роли, которым разрешено запускать процесс |
| `Actions` | `List<ActionDefinition>` | Список действий |
| `Predicates` | `List<PredicateDefinition>` | Список предикатов |
| `States` | `List<StateDefinition>` | Список состояний |
| `Transitions` | `List<TransitionDefinition>` | Список переходов |

---

## Runtime-классы (Runtime/)

Классы, представляющие экземпляры процессов и результаты операций.

### ProcessInstance

Экземпляр запущенного процесса (связывает объект с шаблоном и хранит текущее состояние).

| Поле | Тип | Описание |
|------|-----|----------|
| `ObjectId` | `string` | Идентификатор объекта |
| `TemplateClass` | `string` | Класс, по которому найден шаблон |
| `CurrentState` | `string` | Текущее состояние процесса |

### OperationResult

Результат выполнения команды движком процессов.

| Поле | Тип | Описание |
|------|-----|----------|
| `Success` | `bool` (init) | Успешность операции |
| `Message` | `string` (init) | Сообщение о результате или ошибке |
| `StateBefore` | `string?` (init) | Состояние до операции |
| `StateAfter` | `string?` (init) | Состояние после операции |

#### Методы

- `static OperationResult Ok(string message, string? stateBefore, string? stateAfter)` — создаёт успешный результат.
- `static OperationResult Fail(string message, string? stateBefore)` — создаёт результат-ошибку (`Success = false`, `StateAfter = StateBefore`).

---

## Аудит-журнал (Engine/AuditLog.cs)

### AuditLogEntry

Запись журнала обработки команд (формат JSON/JSONL).

| Поле | JSON-имя | Тип | Описание |
|------|----------|-----|----------|
| `Command` | `command` | `object` | Команда: `{type, user, object}` для `start`; `{type, user, object, action}` для `action` |
| `User` | `user` | `string` | Идентификатор пользователя |
| `Object` | `object` | `string` | Идентификатор объекта |
| `StateBefore` | `state_before` | `string?` | Состояние до команды; `null` для первого `start` |
| `StateAfter` | `state_after` | `string?` | Состояние после команды |
| `Result` | `result` | `string` | `"accepted"`, `"rejected"` или `"error"` |
| `Reason` | `reason` | `string?` | Причина отказа; `null` при `accepted` (не сериализуется в JSON) |

### IAuditLog (интерфейс)

```csharp
void Write(AuditLogEntry entry);
```

Каждая команда (успех, отказ, ошибка) записывается в журнал.

### JsonLinesLog

Запись в JSONL-файл (один JSON-объект на строку). Реализует `IAuditLog` и `IDisposable`. Конструктор: `JsonLinesLog(StreamWriter writer)`.

### MemoryLog

In-memory журнал для тестов. Реализует `IAuditLog`. Хранит записи в `List<AuditLogEntry> Entries`.

---

## Engine-классы (Engine/)

### ClassRegistry

Реестр классов объектов с поддержкой наследования.

#### Методы

- `void Load(ClassesFile file)` — загружает определения классов в реестр.
- `ObjectClassDefinition GetClass(string classId)` — возвращает определение класса. Ошибка: `KeyNotFoundException`, если класс не найден.
- `bool Exists(string classId)` — проверяет существование класса.
- `List<string> GetInheritanceChain(string classId)` — цепочка наследования от данного класса до корневого (включая сам класс). Ошибка: `InvalidOperationException` при циклах в иерархии.
- `bool IsOfClass(string objectClassId, string classId)` — `true`, если класс объекта совпадает с `classId` или является его потомком.
- `List<ParameterDefinition> GetEffectiveParameters(string classId)` — эффективные параметры с учётом наследования. Обход идёт от корня к потомку; потомок переопределяет `min`/`max`, но **не** `type`. Возвращает итоговый набор параметров.

### UserRegistry

Реестр пользователей и ролей.

#### Методы

- `void Load(UsersFile file)` — загружает роли и пользователей.
- `UserDefinition GetUser(string userId)` — возвращает пользователя. Ошибка: `KeyNotFoundException`, если не найден.
- `bool HasAnyRole(string userId, List<string> roleIds)` — `true`, если у пользователя есть хотя бы одна из указанных ролей.
- `bool Exists(string userId)` — проверяет существование пользователя.

### TemplateRegistry

Реестр шаблонов процессов. Привязка строго к указанному классу — **без наследования** шаблонов.

#### Методы

- `void Load(ProcessTemplateDefinition template)` — регистрирует шаблон (привязывает к его классу).
- `ProcessTemplateDefinition? GetActingTemplate(string classId)` — ищет шаблон строго по указанному классу. Если для этого класса шаблон не зарегистрирован, возвращает `null`. Поиск вверх по цепочке наследования **не выполняется**.

### ObjectRegistry

Реестр готовых объектов из конфигурации с подстановкой значений по умолчанию и приведением типов.

#### Методы

- `void Load(ObjectsFile file, ClassRegistry classes)` — загружает объекты. Для каждого объекта:
  1. Вычисляет эффективные параметры класса (`GetEffectiveParameters`).
  2. Для каждого параметра: берёт значение из `Values` объекта; если поле отсутствует — берёт `Default` из определения параметра; если обоих нет — параметр пропускается.
  3. Применяет `CoerceValue` для приведения типа (YamlDotNet десериализует `Dictionary<string, object?>` как строки).
- `ObjectDefinition? GetObject(string objectId)` — возвращает объект; `null` если не найден.
- `bool Exists(string objectId)` — проверяет существование объекта.

#### CoerceValue (private)

Приводит значение к C#-типу по `ParameterType`:

| ParameterType | Результат |
|---------------|-----------|
| `Integer` | `Convert.ToInt32` |
| `Decimal` | `Convert.ToDecimal` |
| `String` | `Convert.ToString` |

`null` остаётся `null`.

### ConditionEvaluator

Вычислитель предикатов и условий. Принимает `ClassRegistry` через конструктор.

#### Методы

- `bool EvaluatePredicate(PredicateDefinition pred, string classId, Dictionary<string, object?> values)` — вычисляет предикат для объекта заданного класса:
  - предикат класса (`Class != null`) — проверяет `IsOfClass`;
  - `filled` — значение параметра не `null`;
  - `in_range` — берёт эффективные параметры и проверяет `Min`/`Max`;
  - строки — допустимы только `=` и `!=` (строковое сравнение);
  - прочие операторы — числовое сравнение через `decimal` (значение приводится через `TryDecimal`).
- `bool EvaluateCondition(List<List<string>>? condition, Dictionary<string, PredicateDefinition> predicateMap, string classId, Dictionary<string, object?> values)` — вычисляет условие в ДНФ:
  - `null` или пустое условие — `true` (безусловный переход);
  - внешний цикл — ИЛИ, внутренний — И;
  - префикс `not ` отрицает предикат;
  - ошибка: `InvalidOperationException`, если предикат не найден.
- `internal static bool TryDecimal(object? v, out decimal d)` — пытается привести значение к `decimal`; поддерживает числовые типы и строки.

### ProcessEngine

Главный класс движка. Конструктор принимает `ClassRegistry`, `UserRegistry`, `TemplateRegistry`, `ObjectRegistry`, `IAuditLog`.

Две команды:
- **`start`** — запускает процесс над существующим объектом.
- **`action`** — выполняет действие над объектом с запущенным процессом.

Каждая команда (успех, отказ, ошибка) записывается в аудит-журнал.

#### Методы

- `OperationResult Start(string userId, string objectId)` — запускает процесс:
  1. проверяет существование пользователя и объекта;
  2. проверяет, что процесс над объектом ещё не запущен;
  3. ищет шаблон по классу объекта (`GetActingTemplate`);
  4. проверяет роль пользователя (`CreateRoles`);
  5. находит начальное состояние (`Initial = true`);
  6. создаёт `ProcessInstance`, записывает в журнал.
- `OperationResult Act(string userId, string objectId, string actionId)` — выполняет действие:
  1. находит объект и процесс;
  2. находит шаблон;
  3. проверяет, что состояние не конечное, и роль пользователя;
  4. фильтрует переходы по `from` + `action`;
  5. вычисляет условия ДНФ для каждого кандидата;
  6. ровно одно совпадение — переход выполняется; ноль — ошибка (условие не выполнено); больше одного — ошибка неоднозначности шаблона.
- `ProcessInstance? GetProcess(string objectId)` — возвращает процесс по id объекта; `null` если процесс не запущен.

#### Формат записи журнала

| Поле | `start` | `action` |
|------|---------|----------|
| `command.type` | `"start"` | `"action"` |
| `command.user` | id пользователя | id пользователя |
| `command.object` | id объекта | id объекта |
| `command.action` | — | id действия |
| `state_before` | `null` (первый запуск) | текущее состояние |
| `state_after` | начальное состояние | новое состояние (или прежнее при отказе) |
| `result` | `"accepted"` / `"rejected"` / `"error"` | `"accepted"` / `"rejected"` / `"error"` |
| `reason` | `null` при accepted, иначе текст | `null` при accepted, иначе текст |

---

## Загрузчик данных

### YamlLoader

Статический класс для десериализации YAML в модели. Использует `UnderscoredNamingConvention` (отображение snake_case на PascalCase-свойства) и `LowerCaseNamingConvention` для enum-значений.

#### Методы

- `static ClassesFile LoadClasses(string yaml)` — загружает файл классов.
- `static UsersFile LoadUsers(string yaml)` — загружает файл ролей и пользователей.
- `static ProcessTemplateDefinition LoadTemplate(string yaml)` — загружает шаблон процесса.
- `static ObjectsFile LoadObjects(string yaml)` — загружает файл готовых объектов.

---

## Сервис-конечный автомат (Service/)

Отдельный модуль, реализующий конечный автомат с очередью сообщений. Не зависит от движка процессов — самостоятельный компонент.

### Message

Сообщение для очереди автомата.

| Поле | Тип | Описание |
|------|-----|----------|
| `Event` | `string` (get) | Идентификатор события |
| `Data` | `object?` (get) | Произвольные данные сообщения; `null`, если данных нет |

Конструктор: `Message(string @event, object? data = null)`.

### StateMachineService

Сервис-класс, который сам является конечным автоматом с очередью сообщений. Конфигурируется динамически в рантайме: состояния, переходы и обработчики можно добавлять в любой момент, в том числе после старта.

#### Свойства

| Свойство | Тип | Описание |
|----------|-----|----------|
| `CurrentState` | `string?` | Текущее состояние автомата; `null` до вызова `SetInitialState` |
| `QueueCount` | `int` | Количество сообщений в очереди |
| `States` | `IReadOnlyCollection<string>` | Множество зарегистрированных состояний |
| `Data` | `Dictionary<string, object?>` | Хранилище данных сервиса — обработчики могут читать и изменять значения; изменения логируются автоматически |

#### Конструктор

`StateMachineService(Action<string>? log = null)` — принимает опциональный callback для логирования. Каждое действие (добавление состояния, обработка сообщения, переход) логируется с подробным описанием.

#### Методы

- `void AddState(string stateId)` — зарегистрировать новое состояние. Ошибка: `InvalidOperationException`, если состояние уже существует.
- `void SetInitialState(string stateId)` — установить текущее состояние. Ошибка: `InvalidOperationException`, если состояние не зарегистрировано.
- `void AddTransition(string from, string eventId, string to)` — добавить переход: из состояния `from` по событию `eventId` в состояние `to`. Ошибка: `InvalidOperationException`, если исходное или целевое состояние не зарегистрировано.
- `void RegisterHandler(string eventId, Action<Message> handler)` — зарегистрировать обработчик события. Если обработчик для этого события уже есть — заменяет его.
- `void Enqueue(Message message)` — добавить сообщение в конец очереди (FIFO).
- `bool ProcessNext()` — извлечь следующее сообщение из очереди и обработать. Сначала вызывается обработчик (если зарегистрирован), затем выполняется переход (если задан для текущего состояния и события). Возвращает `false`, если очередь пуста.
- `int ProcessAll()` — обработать все сообщения в очереди последовательно. Возвращает количество обработанных.

#### Логика обработки сообщения (`ProcessNext`)

1. Извлечь сообщение из очереди (FIFO);
2. Если есть обработчик для `message.Event` — вызвать его (обработчик может менять `Data`);
3. Если есть переход `(CurrentState, message.Event) → target` — выполнить переход;
4. Обработчик и переход — независимые механизмы: могут работать вместе, по отдельности или отсутствовать.

#### Логирование

Каждое действие логируется через callback `Action<string>` с тегами:
- `[+STATE]` — добавление состояния
- `[INIT]` — установка начального состояния
- `[+TRANSITION]` — добавление перехода
- `[+HANDLER]` / `[~HANDLER]` — регистрация / замена обработчика
- `[ENQUEUE]` — добавление сообщения в очередь
- `[PROCESS]` — извлечение и обработка сообщения
- `[HANDLER]` — результат вызова обработчика (с diff данных)
- `[TRANSITION]` / `[NO TRANSITION]` — выполнение или отсутствие перехода
- `[PROCESS ALL]` — начало/завершение пакетной обработки

---

## Процессы и жизненный цикл

### Жизненный цикл задачи (все состояния, переходы, условия)

Жизненный цикл описан в `task_lifecycle.yaml`.

**7 состояний:**

| Состояние | Название | Роли | Признак |
|-----------|----------|------|---------|
| `backlog` | Бэклог | analyst, pm | начальное |
| `analysis` | Анализ | analyst | |
| `development` | Разработка | developer | |
| `review` | Ревью | developer | |
| `testing` | Тестирование | tester | |
| `done` | Выполнено | — | конечное |
| `cancelled` | Отменено | — | конечное |

**8 действий:** `analyze`, `start_dev`, `submit_review`, `approve`, `reject`, `pass_test`, `fail_test`, `cancel`.

**7 предикатов:**

| Предикат | Вид | Описание |
|----------|-----|----------|
| `has_title` | `filled` | Заполнен заголовок |
| `has_description` | `filled` | Заполнено описание |
| `priority_in_range` | `in_range` | Приоритет в допустимых границах |
| `estimated_filled` | `filled` | Заполнена оценка |
| `estimated_in_range` | `in_range` | Оценка в допустимых границах |
| `high_priority` | `priority <= 2` | Высокий приоритет |
| `small_task` | `estimated_hours <= 4` | Малая задача (до 4 часов) |

**Диаграмма состояний:**

```
                         +-----------------------------+
                         |            cancel           |
                         v                             |
   +---------+ analyze +----------+ start_dev* +-------------+
   | backlog |-------->| analysis |----------->| development |---cancel--> [cancelled]
   +---------+         +----------+            +-------------+
     |                     |                      |   ^   ^
     |         reject      |          submit_review   |   |
     |   +-----------------+                      v   |   |
     |   |                                    +--------+   |
     +---cancel--> [cancelled]                | review |   |
                                              +--------+   |
                                   approve**  |   |  reject|
                          +-------------------+   +--------+
                          |                   |
              (high_priority AND small_task)   | (NOT high_priority) OR (NOT small_task)
                          v                   v
                       [done]            +---------+
                          ^              | testing |
                          |              +---------+
                          |   pass_test   |       | fail_test
                          +---------------+       +--------> development
```

Список переходов:

```
backlog     --analyze-->       analysis
backlog     --cancel-->        cancelled
analysis    --start_dev-->     development  [условие: has_title И has_description И priority_in_range И estimated_filled И estimated_in_range]
analysis    --reject-->        backlog
development --submit_review--> review
development --cancel-->        cancelled
review      --approve-->       done         [условие: high_priority И small_task]
review      --approve-->       testing      [условие: (NOT high_priority) ИЛИ (NOT small_task)]
review      --reject-->        development
testing     --pass_test-->     done
testing     --fail_test-->     development
```

`*` — переход `start_dev` выполняется только если заполнены заголовок и описание, приоритет в допустимых границах, оценка заполнена и в допустимых границах.

`**` — действие `approve` из состояния `review` имеет **два** перехода с разными условиями:

- **Быстрый трек** (`high_priority` И `small_task`) — высокий приоритет (priority ≤ 2) и малая задача (estimated_hours ≤ 4) → сразу в `done` (тестирование пропускается).
- **Обычный трек** (`NOT high_priority` ИЛИ `NOT small_task`) — всё остальное → в `testing`.

Условия взаимоисключающие (отрицание по закону де Моргана), поэтому для любого объекта подходит ровно один переход. Если бы подошло несколько, движок вернул бы ошибку неоднозначности.

### Конфигурационные объекты (objects.yaml)

Объекты загружаются из `objects.yaml` и служат входными данными для процессов.

| Объект | Класс | Описание |
|--------|-------|----------|
| `task-1` | `task` | priority=2, estimated_hours=3 — быстрый трек |
| `task-normal` | `task` | priority=3, estimated_hours=10 — обычный трек |
| `task-minimal` | `task` | Без параметров — получает default (priority=3, estimated_hours=8) |
| `task-explicit-null` | `task` | priority=null (явный null не заменяется default) |
| `task-no-desc` | `task` | Без описания — условие start_dev не выполнится |
| `bug-1` | `bug` | Наследует параметры task, добавляет severity |
| `feature-1` | `feature` | Наследует параметры task, добавляет story_points |

### Логика наследования классов

В YAML определена иерархия:

```
task (корень)
 |-- bug      (наследует task)
 `-- feature  (наследует task)
```

- `bug` переопределяет параметр `priority` (min=1, max=3 вместо 1–5) и добавляет `severity`, `steps_to_reproduce`.
- `feature` добавляет `story_points`.
- `GetEffectiveParameters` обходит цепочку от корня к потомку: потомок может переопределить `min`/`max` параметра, но тип наследуется от родителя и изменён быть не может.

### Привязка шаблона к классу

Шаблон процесса привязывается строго к указанному в поле `class` классу. `GetActingTemplate` выполняет прямой поиск по классу — **не** поднимается по цепочке наследования. Шаблон `task_lifecycle` привязан к `class: task`, поэтому `bug` и `feature` **не имеют** автоматически действующего шаблона. Для подклассов необходимо регистрировать отдельные шаблоны.

### Условия переходов в ДНФ

Условие перехода — `List<List<string>>`:

- **внешний список** — дизъюнкция (ИЛИ);
- **внутренний список** — конъюнкция (И);
- префикс `not ` перед id предиката отрицает его;
- `null` или пустое условие — переход безусловный.

Примеры из `task_lifecycle.yaml`:

| YAML | Логическая формула |
|------|--------------------|
| `[[high_priority, small_task]]` | `high_priority` И `small_task` — одна конъюнкция из двух предикатов |
| `[[not high_priority], [not small_task]]` | `(NOT high_priority)` ИЛИ `(NOT small_task)` — две конъюнкции из одного элемента |

Вторая запись — это отрицание первой по закону де Моргана, поэтому два перехода `approve` покрывают все случаи и не пересекаются.

---

## Паттерны проектирования

| Паттерн | Где используется |
|---------|-----------------|
| **Type Object** | Классы объектов описаны данными (YAML), а не C#-классами. Один C# тип `ObjectDefinition` представляет объекты любого класса |
| **Interpreter** (процедурный) | ДНФ-условия разбираются и вычисляются `ConditionEvaluator`: обход внешнего списка (OR), внутреннего (AND), `not`-отрицание, делегирование к `EvaluatePredicate` |
| **Command** | Две команды (`start`, `action`) — входные точки `ProcessEngine`. Каждая команда сериализуется в JSON-объект и записывается в аудит-журнал |

---

## Тестирование

19 тестов в `ProcessEngineTests.cs` (xUnit 2.9.3):

| Тест | Описание |
|------|----------|
| `FullPath_FastTrack_ToDone` | Быстрый трек: priority=2, hours=3 → сразу done |
| `FullPath_NormalRoute_ThroughTesting` | Обычный трек: priority=3, hours=10 → через testing |
| `ReturnFromReview_BackToDevelopment` | Возврат с ревью на доработку |
| `ActionWithoutRole_Rejected` | Отказ пользователю без нужной роли |
| `ConditionNotMet_Rejected` | Отказ при невыполненном условии (нет описания) |
| `InheritanceOverridesParameterRange` | bug переопределяет max priority |
| `FeatureInheritsAndAddsParams` | feature наследует task и добавляет story_points |
| `DefaultValuesApplied` | default-значения подставляются при отсутствии |
| `ExplicitNull_NotReplacedByDefault` | Явный null не заменяется default |
| `LogRecordsSuccessesAndRejections` | Лог содержит accepted и rejected записи |
| `RejectionDoesNotChangeState` | Отказ не меняет состояние |
| `DuplicateStart_Rejected` | Повторный запуск процесса отклоняется |
| `ActionInFinalState_Rejected` | Действие в конечном состоянии отклоняется |
| `StartWithoutRole_Rejected` | Запуск без роли create_roles |
| `DnfOrBranches_BothGroupsTrue` | ДНФ: OR-ветвление, оба дизъюнкта истинны |
| `AmbiguousTransitions_Error` | Неоднозначные переходы → ошибка шаблона |
| `ClassPredicate_BugIsOfClassTask` | IsOfClass: bug является подклассом task |
| `StartWithoutTemplate_Rejected` | Запуск для объекта без шаблона |
| `StartNonExistentObject_Rejected` | Запуск для несуществующего объекта |

19 тестов в `StateMachineServiceTests.cs` для `StateMachineService`.

**Итого: 38 тестов.**

---

## ОТЛИЧИЯ ОТ ПРОШЛОЙ ВЕРСИИ

Ниже описаны изменения, внесённые после обновления задания (новый `task_3-1-1.md`). Для тех, кто ранее изучал проект, — что именно поменялось и почему.

### 1. Архитектура ProcessEngine — новый API

**Было:** движок создавал объекты (`CreateObject`), выполнял действия (`PerformAction`), редактировал параметры (`ModifyParameter`). Объекты хранились как `ProcessObject` с `ParameterValues` и `History`.

**Стало:** объекты загружаются из `objects.yaml` через `ObjectRegistry`. Движок принимает только две команды:
- `Start(userId, objectId)` — запускает процесс над существующим объектом
- `Act(userId, objectId, actionId)` — выполняет действие

Удалены: `CreateObject`, `PerformAction`, `ModifyParameter`, `GetAvailableActions`, `GetObject`, `GetHistory`.

### 2. Runtime-модели

**Было:** `ProcessObject` (Id int, ClassId, CurrentState, ParameterValues, History), `HistoryEntry`, `OperationType` enum.

**Стало:** `ProcessInstance` (ObjectId string, TemplateClass, CurrentState) — минимальная модель. `OperationResult` изменён: вместо `Object: ProcessObject?` теперь `StateBefore`/`StateAfter: string?`.

### 3. Объекты из конфигурации (ObjectRegistry)

**Было:** объекты создавались динамически через `CreateObject`.

**Стало:** объекты загружаются из `objects.yaml`. `ObjectRegistry.Load` применяет default-значения из определения класса и `CoerceValue` для приведения типов (YamlDotNet десериализует `Dictionary<string, object?>` значения как строки).

### 4. Аудит-журнал (AuditLog)

**Было:** история хранилась в `ProcessObject.History` как `List<HistoryEntry>`.

**Стало:** отдельная подсистема журналирования через `IAuditLog`. Каждая команда (успех, отказ, ошибка) записывается в `AuditLogEntry` формата JSON. Реализации: `JsonLinesLog` (JSONL-файл) и `MemoryLog` (для тестов).

### 5. StateDefinition — убрано EditParameters

**Было:** `StateDefinition` содержал поле `EditParameters: bool`, разрешающее редактирование параметров в состоянии.

**Стало:** поле удалено. Редактирование параметров не является частью нового API (`ModifyParameter` удалён).

### 6. ParameterDefinition — добавлено Default

**Было:** `ParameterDefinition` не имел поля `Default`.

**Стало:** добавлено `Default: object?` — значение по умолчанию. Подставляется при загрузке объекта, если поле отсутствует. Явный `null` в `objects.yaml` **не** заменяется значением по умолчанию.

### 7. TemplateRegistry — привязка строго к классу

**Было:** `GetActingTemplate` поднимался по цепочке наследования (`GetInheritanceChain`) и возвращал шаблон первого класса-предка.

**Стало:** прямое соответствие — шаблон ищется строго по указанному классу. Подклассы (`bug`, `feature`) **не наследуют** шаблон родительского класса `task` автоматически.

### 8. Предикаты — small_task вместо is_bug

**Было:** предикат `is_bug` (принадлежность к классу `bug`). Fast-track: `is_bug AND high_priority` → done.

**Стало:** предикат `small_task` (`estimated_hours <= 4`). Fast-track: `high_priority AND small_task` → done. Условие ветвления теперь зависит от параметров объекта (приоритет и оценка), а не от класса.

### 9. ConditionEvaluator — исправление типов

**Было:** строковые значения при операторах `<`, `<=`, `>`, `>=` возвращали `false` (все нестроковые операторы отсекались в string-ветке).

**Стало:** string-ветка обрабатывает только `=` и `!=`. Остальные операторы проваливаются в числовую ветку `TryDecimal`, что позволяет корректно сравнивать значения, десериализованные YamlDotNet как строки.
