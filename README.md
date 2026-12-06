# Задания 3-1-1, 3-1-2 и 3-2. Приёмы моделирования бизнес-логики

**Вариант 4** - Жизненный цикл задачи в системе управления проектами + Взаимодействие процессов
**Вариант 1 (3-2)** - ТОиР медицинского оборудования ИВЛ (ГОСТ Р 58451-2019)

---

## 1. Постановка задачи

Сделать движок процессов - он ведёт жизненный цикл объектов по шаблону из YAML, а не из кода. Дополнительно - сервис-конечный автомат с очередью сообщений: сообщение содержит событие, по нему вызывается обработчик и (опционально) переход. Состояния, переходы и обработчики добавляются в рантайме.

Что должен уметь движок процессов:

- Классы объектов описываются в YAML с наследованием параметров (паттерн Type Object);
- Объекты загружаются из конфигурации (objects.yaml), значения по умолчанию подставляются из описания класса;
- Шаблон процесса задаёт состояния, действия, переходы с условиями в ДНФ и ограничениями по ролям;
- Шаблон привязан к классу; подклассы **наследуют** шаблон ближайшего предка, если собственного нет;
- Редактирование параметров объекта с проверкой типа и диапазона из эффективных параметров класса;
- Две команды: `start(user, object)` запускает процесс над объектом, `action(user, object, action)` выполняет действие;
- Если сразу несколько переходов подходят по условиям - это ошибка шаблона, действие не выполняется;
- Все операции записываются в аудит-лог (JSON Lines);
- Операции атомарны: если что-то пошло не так, состояние процесса не меняется.

## 2. Предметная область

### 2.1 Классы объектов

Три типа задач в иерархии. Подкласс наследует параметры родителя, может сузить диапазоны или добавить свои.

| Класс | Родитель | Собственные параметры |
|-------|----------|----------------------|
| Задача (task) | - | title (string), description (string), priority (int, 1-5), estimated_hours (decimal, 0.5-1000) |
| Баг (bug) | Задача | priority (int, 1-**3** - сужен), severity (int, 1-5), steps_to_reproduce (string) |
| Фича (feature) | Задача | story_points (int, 1-21) |

Баг - задача с суженным приоритетом (макс. 3 вместо 5) и двумя доп. полями. Фича добавляет story_points.

### 2.2 Роли и пользователи

| Пользователь | Роли |
|-------------|------|
| Анна К. (anna) | аналитик, менеджер проекта |
| Иван С. (ivan) | разработчик |
| Мария П. (maria) | тестировщик |
| Дмитрий В. (dmitry) | разработчик, тестировщик |

Создавать задачи могут только аналитики и менеджеры (`create_roles`). Действия в каждом состоянии доступны только определённым ролям.

### 2.3 Готовые объекты

Объекты загружаются из `objects.yaml`. Каждый привязан к классу и может содержать значения параметров. Если значение не задано - берётся `default` из класса.

| Объект | Класс | Назначение |
|--------|-------|-----------|
| task-1 | task | Быстрый трек (priority=2, hours=3) |
| task-normal | task | Обычный трек (priority=3, hours=10) |
| task-minimal | task | Все значения из default (priority=3, hours=8) |
| task-explicit-null | task | Явный null: priority=null при default=3 |
| task-no-desc | task | Без описания - start_dev не пройдёт |
| bug-1 | bug | Демонстрация наследования |
| feature-1 | feature | Демонстрация наследования |

### 2.4 Жизненный цикл задачи

7 состояний (1 начальное, 2 конечных), 11 переходов, 8 действий, 7 предикатов.

- **Быстрый путь** (high_priority AND small_task, т.е. priority ≤ 2 И estimated_hours ≤ 4): бэклог -> анализ -> разработка -> ревью -> **выполнено** (минуя тестирование);
- **Обычный путь**: бэклог -> анализ -> разработка -> ревью -> **тестирование** -> выполнено.

#### Предикаты

| Предикат | Тип | Описание |
|----------|-----|----------|
| has_title | параметр, filled | Название заполнено |
| has_description | параметр, filled | Описание заполнено |
| priority_in_range | параметр, in_range | Приоритет в допустимом диапазоне класса |
| estimated_filled | параметр, filled | Оценка трудозатрат заполнена |
| estimated_in_range | параметр, in_range | Оценка в допустимом диапазоне класса |
| high_priority | параметр, ≤ 2 | Приоритет ≤ 2 |
| small_task | параметр, ≤ 4 | Оценка трудозатрат ≤ 4 часов |

## 3. Архитектура решения

### 3.1 Структура проекта

```
Labs/
├── TaskTrackerApp.slnx
└── src/
    ├── TaskTracker.ProcessEngine/              # Библиотека (net9.0, YamlDotNet 16.3.0)
    │   ├── Models/
    │   │   ├── Definitions.cs                  # Модели YAML-определений
    │   │   └── ParameterType.cs                # Перечисление типов параметров
    │   ├── Engine/
    │   │   ├── ProcessEngine.cs                # Движок процессов (start / act)
    │   │   ├── Registries.cs                   # ClassRegistry, UserRegistry, TemplateRegistry, ObjectRegistry
    │   │   ├── ConditionEvaluator.cs           # Вычислитель предикатов и условий ДНФ
    │   │   └── AuditLog.cs                     # IAuditLog, JsonLinesLog (JSONL), MemoryLog (тесты)
    │   ├── Runtime/
    │   │   └── Runtime.cs                      # ProcessInstance, OperationResult
    │   ├── Service/
    │   │   ├── Message.cs                      # Сообщение (event + data)
    │   │   └── StateMachineService.cs          # Сервис-КА с очередью сообщений
    │   └── YamlLoader.cs                       # Загрузка YAML-конфигурации
    ├── TaskTracker.Web/                         # Blazor Server GUI (net9.0, Bootstrap 5)
    │   ├── Services/
    │   │   └── ProcessEngineService.cs         # Singleton-обёртка: многошаблонный режим
    │   ├── Components/Pages/
    │   │   └── Home.razor                      # Главная страница: объекты, связи, аудит-лог
    │   └── Data/                               # YAML-данные (все сценарии: 3-1-1 + 3-1-2 + 3-2)
    │       ├── classes.yaml                    # Все классы (task/bug/feature + order/company/notification + ventilator/sensor/battery)
    │       ├── users.yaml                      # Все роли и пользователи (вкл. engineer, clinic_rep)
    │       ├── objects.yaml                    # Все объекты (вкл. 3 ИВЛ + 3 датчика + 3 АКБ с links)
    │       ├── task_lifecycle.yaml             # Шаблон задачи (3-1-1)
    │       ├── order_lifecycle.yaml            # Шаблон заказа (3-1-2)
    │       ├── company_lifecycle.yaml          # Шаблон заказчика (3-1-2)
    │       ├── notification_lifecycle.yaml     # Шаблон уведомления (3-1-2)
    │       ├── ventilator_lifecycle.yaml       # Шаблон ИВЛ (3-2)
    │       ├── sensor_lifecycle.yaml           # Шаблон датчика кислорода (3-2)
    │       └── battery_lifecycle.yaml          # Шаблон АКБ (3-2)
    └── TaskTracker.ProcessEngine.Tests/        # xUnit-тесты (61 сценарий)
        ├── ProcessEngineTests.cs               # 20 тестов движка процессов
        ├── StateMachineServiceTests.cs         # 19 тестов сервиса-КА
        ├── InteractionTests.cs                 # 5 тестов взаимодействия процессов (3-1-2)
        ├── ServiceLogFixture.cs                # Фикстура логирования в файл
        └── TestData/
            ├── classes.yaml                    # 3 класса с наследованием (+ default-значения)
            ├── users.yaml                      # 4 роли, 4 пользователя
            ├── objects.yaml                    # 6 готовых объектов
            ├── task_lifecycle.yaml             # Шаблон жизненного цикла задачи
            ├── ambiguous_template.yaml         # Шаблон для теста неоднозначности
            ├── interaction_classes.yaml        # Классы 3-1-2: order, company, notification
            ├── interaction_users.yaml          # Роли/пользователи 3-1-2: manager, inspector
            ├── interaction_objects.yaml        # Объекты 3-1-2 с именованными связями (links)
            ├── order_lifecycle.yaml            # Шаблон заказа (emit/on_event, process-предикаты)
            ├── company_lifecycle.yaml          # Шаблон проверки заказчика (emit customer_changed)
            ├── notification_lifecycle.yaml     # Шаблон уведомления (on_event order_returned)
            ├── tor_classes.yaml               # Классы 3-2: ventilator, oxygen_sensor, battery
            ├── tor_users.yaml                 # Роли/пользователи 3-2: engineer, clinic_rep
            ├── tor_objects.yaml               # Объекты 3-2: 3 ИВЛ + 3 датчика + 3 АКБ
            ├── ventilator_lifecycle.yaml       # Шаблон ИВЛ (per-transition roles, emit, linked predicates)
            ├── sensor_lifecycle.yaml           # Шаблон датчика (emit component_fault, on_event)
            └── battery_lifecycle.yaml          # Шаблон АКБ (emit component_fault, on_event)
```

### 3.2 Применённые паттерны проектирования

| Паттерн | Где применён | Назначение |
|---------|-------------|-----------|
| Type Object | `ObjectClassDefinition`, `ClassRegistry` | Классы объектов описаны данными (YAML), а не классами языка |
| Flyweight | `TemplateRegistry` | Один шаблон процесса разделяется между всеми объектами класса |
| Specification (Interpreter, процедурный) | `PredicateDefinition`, `ConditionEvaluator` | Предикаты - объекты-правила, собираются в ДНФ; evaluator обходит их процедурно |
| Command | `ProcessEngine` (Start / Act) | Операция проверяется, выполняется и пишется в аудит-лог |
| State | `StateDefinition`, `TransitionDefinition` | Состояния и переходы жизненного цикла из YAML-шаблона |
| Audit Log | `IAuditLog`, `JsonLinesLog`, `MemoryLog` | Журнал всех операций в формате JSON Lines |
| Observer | `StateMachineService.RegisterHandler` | Обработчики подписываются на события, вызываются при обработке |
| Message Queue | `StateMachineService._queue` | Очередь сообщений FIFO |

## 4. UML-диаграммы

### 4.1 Диаграмма классов

| Класс | Назначение |
|-------|-----------|
| ProcessEngine | `Start` и `Act` + запись в аудит-лог |
| ClassRegistry | Классы, наследование, итоговые параметры |
| UserRegistry | Пользователи, проверка ролей |
| TemplateRegistry | Шаблоны процессов, поиск по цепочке наследования классов |
| ObjectRegistry | Загрузка объектов, default-значения, приведение типов |
| ConditionEvaluator | Предикаты и условия переходов (ДНФ) |
| ProcessInstance | Экземпляр процесса: текущее состояние |
| OperationResult | Результат операции: успех/ошибка + состояние до/после |
| IAuditLog / JsonLinesLog / MemoryLog | Аудит-лог: интерфейс, JSONL (файл), in-memory (тесты) |
| YamlLoader | Загрузка классов, пользователей, объектов, шаблонов из YAML |
| StateMachineService | Конечный автомат с очередью сообщений (доп. задание) |
| Message | Сообщение КА: событие + данные |

```mermaid
classDiagram
    direction TB

    class ProcessEngine {
        +Start(userId, objectId) OperationResult
        +Act(userId, objectId, actionId) OperationResult
        +GetProcess(objectId) ProcessInstance
    }
    class ClassRegistry {
        +Load(ClassesFile)
        +GetClass(classId) ObjectClassDefinition
        +GetInheritanceChain(classId) List~string~
        +IsOfClass(objectClassId, classId) bool
        +GetEffectiveParameters(classId) List~ParameterDefinition~
    }
    class UserRegistry {
        +Load(UsersFile)
        +GetUser(userId) UserDefinition
        +HasAnyRole(userId, roleIds) bool
        +Exists(userId) bool
    }
    class TemplateRegistry {
        +Load(ProcessTemplateDefinition)
        +GetActingTemplate(classId) ProcessTemplateDefinition
    }
    class ObjectRegistry {
        +Load(ObjectsFile, ClassRegistry)
        +GetObject(objectId) ObjectDefinition
        +Exists(objectId) bool
    }
    class ConditionEvaluator {
        +EvaluatePredicate(pred, classId, values) bool
        +EvaluateCondition(condition, predicateMap, classId, values) bool
    }
    class ProcessInstance {
        +string ObjectId
        +string TemplateClass
        +string CurrentState
    }
    class OperationResult {
        +bool Success
        +string Message
        +string StateBefore
        +string StateAfter
        +Ok(msg, before, after)$ OperationResult
        +Fail(msg, before)$ OperationResult
    }
    class IAuditLog {
        <<interface>>
        +Write(AuditLogEntry)
    }
    class AuditLogEntry {
        +object Command
        +string User
        +string Object
        +string StateBefore
        +string StateAfter
        +string Result
        +string Reason
    }
    class ObjectClassDefinition {
        +string Id
        +string Title
        +string Parent
        +List~ParameterDefinition~ Parameters
    }
    class ParameterDefinition {
        +string Id
        +string Title
        +ParameterType Type
        +decimal Min
        +decimal Max
        +object Default
    }
    class ParameterType {
        <<enumeration>>
        Integer
        Decimal
        String
    }
    class ObjectDefinition {
        +string Id
        +string Class
        +Dictionary Values
    }
    class ProcessTemplateDefinition {
        +string Process
        +string Title
        +string Class
        +List~string~ CreateRoles
        +List~ActionDefinition~ Actions
        +List~PredicateDefinition~ Predicates
        +List~StateDefinition~ States
        +List~TransitionDefinition~ Transitions
    }
    class StateDefinition {
        +string Id
        +string Title
        +bool Initial
        +bool Final
        +List~string~ Roles
    }
    class TransitionDefinition {
        +string From
        +string Action
        +string To
        +List Condition
    }
    class PredicateDefinition {
        +string Id
        +string Parameter
        +string Operator
        +object Value
        +string Class
    }
    class ActionDefinition {
        +string Id
        +string Title
    }
    class YamlLoader {
        +LoadClasses(yaml)$ ClassesFile
        +LoadUsers(yaml)$ UsersFile
        +LoadObjects(yaml)$ ObjectsFile
        +LoadTemplate(yaml)$ ProcessTemplateDefinition
    }

    ProcessEngine --> ClassRegistry : использует
    ProcessEngine --> UserRegistry : использует
    ProcessEngine --> TemplateRegistry : использует
    ProcessEngine --> ObjectRegistry : использует
    ProcessEngine --> ConditionEvaluator : использует
    ProcessEngine --> IAuditLog : пишет лог
    ProcessEngine "1" o-- "*" ProcessInstance : управляет
    ConditionEvaluator --> ClassRegistry : использует
    ObjectRegistry --> ClassRegistry : применяет defaults
    IAuditLog "1" *-- "*" AuditLogEntry : хранит
    ObjectClassDefinition "1" *-- "*" ParameterDefinition
    ParameterDefinition --> ParameterType
    ProcessTemplateDefinition "1" *-- "*" ActionDefinition
    ProcessTemplateDefinition "1" *-- "*" PredicateDefinition
    ProcessTemplateDefinition "1" *-- "*" StateDefinition
    ProcessTemplateDefinition "1" *-- "*" TransitionDefinition
    YamlLoader ..> ObjectClassDefinition : создаёт
    YamlLoader ..> ObjectDefinition : создаёт
    YamlLoader ..> ProcessTemplateDefinition : создаёт
```

### 4.2 Диаграмма состояний

```mermaid
stateDiagram-v2
    state "Бэклог" as backlog
    state "Анализ" as analysis
    state "Разработка" as development
    state "Ревью" as review
    state "Тестирование" as testing
    state "Выполнено" as done
    state "Отменено" as cancelled

    [*] --> backlog : start
    backlog --> analysis : analyze
    backlog --> cancelled : cancel
    analysis --> development : start_dev [условие ДНФ]
    analysis --> backlog : reject
    development --> review : submit_review
    development --> cancelled : cancel
    review --> done : approve [быстрый путь]
    review --> testing : approve [обычный путь]
    review --> development : reject
    testing --> done : pass_test
    testing --> development : fail_test
    done --> [*]
    cancelled --> [*]
```

**Роли по состояниям:**

| Состояние | Роли |
|-----------|------|
| Бэклог (начальное) | аналитик, менеджер проекта |
| Анализ | аналитик |
| Разработка | разработчик |
| Ревью | разработчик |
| Тестирование | тестировщик |
| Выполнено (конечное) | - |
| Отменено (конечное) | - |

**Условия переходов (ДНФ):**

| Переход | Условие |
|---------|---------|
| анализ -> разработка | `[has_title AND has_description AND priority_in_range AND estimated_filled AND estimated_in_range]` |
| ревью -> выполнено (быстрый путь) | `[high_priority AND small_task]` |
| ревью -> тестирование (обычный путь) | `[NOT high_priority] OR [NOT small_task]` |
| все остальные переходы | без условия (разрешены всегда) |

### 4.3 Диаграмма последовательности

Пример: одобряем задачу task-1 (priority=2, hours=3) - она идёт по быстрому пути, минуя тестирование.

```mermaid
sequenceDiagram
    participant C as Клиент
    participant PE as ProcessEngine
    participant OR as ObjectRegistry
    participant TR as TemplateRegistry
    participant UR as UserRegistry
    participant CE as ConditionEvaluator
    participant AL as IAuditLog

    C->>PE: Act("ivan", "task-1", "approve")
    PE->>OR: GetObject("task-1")
    OR-->>PE: {class: task, values: {priority: 2, hours: 3, ...}}
    PE->>TR: GetActingTemplate("task")
    TR-->>PE: task_lifecycle
    PE->>UR: HasAnyRole("ivan", ["developer"])
    UR-->>PE: true
    Note over PE: Найдено 2 перехода<br/>из review по approve
    PE->>CE: EvaluateCondition([[high_priority, small_task]])
    Note over CE: high_priority: 2 ≤ 2 -> true<br/>small_task: 3 ≤ 4 -> true
    CE-->>PE: true (конъюнкция истинна)
    PE->>CE: EvaluateCondition([[not high_priority], [not small_task]])
    Note over CE: Дизъюнкт 1: not high_priority -> false<br/>Дизъюнкт 2: not small_task -> false
    CE-->>PE: false
    Note over PE: Ровно 1 совпадение -> переход в done
    PE->>PE: instance.CurrentState = "done"
    PE->>AL: Write(AuditLogEntry)
    PE-->>C: OperationResult.Ok("done")
```

## 5. Описание реализации

### 5.1 YAML-конфигурация

Четыре YAML-файла. Загрузка через `YamlLoader` (YamlDotNet, формат snake_case).

**classes.yaml** - определения классов объектов с наследованием и default-значениями:

```yaml
classes:
  - id: task
    title: Задача
    parameters:
      - id: priority
        title: Приоритет
        type: integer
        min: 1
        max: 5
        default: 3                      # значение по умолчанию
      - id: estimated_hours
        title: Оценка трудозатрат
        type: decimal
        min: 0.5
        max: 1000
        default: 8
      # ... title, description

  - id: bug
    title: Баг
    parent: task                        # наследует параметры task
    parameters:
      - id: priority                    # переопределяет min/max (1-3)
        title: Приоритет
        min: 1
        max: 3
      # ... severity, steps_to_reproduce
```

**objects.yaml** - готовые объекты (привязаны к классу, значения подставляются из default при отсутствии):

```yaml
objects:
  - id: task-1
    class: task
    values:
      title: "Реализовать авторизацию"
      description: "Добавить OAuth2"
      priority: 2
      estimated_hours: 3

  - id: task-minimal                    # все значения из default
    class: task
```

**users.yaml** - роли и пользователи:

```yaml
roles:
  - id: analyst
    title: Аналитик
  # ... developer, tester, pm

users:
  - id: anna
    name: Анна К.
    roles: [analyst, pm]
  # ... ivan, maria, dmitry
```

**task_lifecycle.yaml** - шаблон процесса: действия, предикаты, состояния, переходы с условиями в ДНФ:

```yaml
process: task_lifecycle
title: Жизненный цикл задачи
class: task                             # привязка строго к классу (не наследуется)
create_roles: [analyst, pm]

predicates:
  - id: high_priority
    parameter: priority
    operator: "<="
    value: 2
  - id: small_task
    parameter: estimated_hours
    operator: "<="
    value: 4

transitions:
  - from: review
    action: approve
    to: done
    condition:                          # ДНФ: список дизъюнктов
      - [high_priority, small_task]     # конъюнкция: оба истинны -> быстрый трек
  - from: review
    action: approve
    to: testing
    condition:
      - [not high_priority]             # дизъюнкт 1: НЕ высокий приоритет
      - [not small_task]                # дизъюнкт 2: ИЛИ НЕ малая задача
```

### 5.2 Движок процессов

`ProcessEngine` - главный класс с двумя командами:

**Start(userId, objectId)** - запуск процесса над объектом:
1. Проверяем существование пользователя и объекта;
2. Проверяем, что процесс ещё не запущен для данного объекта;
3. Ищем шаблон по цепочке наследования класса объекта (от потомка к корню, первый найденный);
4. Проверяем, что у пользователя есть роль из `create_roles`;
5. Создаём `ProcessInstance` в начальном состоянии и пишем в аудит-лог.

**Act(userId, objectId, actionId)** - выполнение действия:
1. Находим объект и экземпляр процесса;
2. Проверяем: состояние не конечное, у пользователя подходящая роль;
3. Собираем все переходы из текущего состояния по этому действию (кандидаты);
4. Для каждого кандидата считаем условие в ДНФ через `ConditionEvaluator`;
5. Подошёл ровно один - выполняем. Ноль - условие не выполнено. Больше одного - ошибка шаблона;
6. Пишем результат в аудит-лог (и успехи, и отказы).

**EditParameter(userId, objectId, parameterId, newValue)** - редактирование параметра объекта:
1. Проверяем существование пользователя и объекта;
2. Если процесс запущен: проверяем, что состояние не конечное, и у пользователя есть роль;
3. Проверяем, что параметр определён в эффективных параметрах класса;
4. Проверяем тип значения (ParameterType: Integer, Decimal, String);
5. Проверяем диапазон (min/max из определения параметра);
6. Обновляем значение и пишем в аудит-лог.

### 5.3 Вычисление условий в ДНФ

`ConditionEvaluator` проверяет условия переходов. Принимает `classId` и словарь значений параметров:

- **Предикат параметра**: берёт значение из словаря и применяет оператор (`filled`, `=`, `!=`, `<`, `<=`, `>`, `>=`, `in_range`). Нет значения - предикат ложен (кроме `filled`). `in_range` проверяет попадание в min/max класса;
- **Предикат класса**: проверяет принадлежность объекта к классу через `ClassRegistry.IsOfClass`;
- **Условие в ДНФ**: внешний список - ИЛИ, внутренний - И. Префикс `not` отрицает предикат. Пустое или `null` условие - переход всегда разрешён.

### 5.4 Реестры

- **ClassRegistry** - хранит классы, строит цепочку наследования, собирает итоговые параметры (с default) и проверяет принадлежность к классу;
- **UserRegistry** - хранит пользователей. `HasAnyRole` проверяет наличие нужной роли;
- **TemplateRegistry** - хранит шаблоны. `GetActingTemplate` ищет шаблон по цепочке наследования классов (от потомка к корню), возвращает первый найденный;
- **ObjectRegistry** - загружает объекты из `objects.yaml`, подставляет default-значения и приводит типы (`int`, `decimal`, `string`) по `ParameterType`.

### 5.5 Аудит-лог

`IAuditLog` - интерфейс аудит-лога с единственным методом `Write(AuditLogEntry)`:

- **JsonLinesLog** - пишет в файл, одна JSON-строка на запись;
- **MemoryLog** - хранит записи в `List<AuditLogEntry>`. Для тестов.

Запись содержит: команду, пользователя, объект, состояние до/после, результат (`accepted` / `rejected` / `error`) и причину отказа.

## 6. Сервис-конечный автомат (3-1-1 Additional)

### 6.1 Описание

`StateMachineService` - сервис-класс, который сам является конечным автоматом с очередью сообщений. В отличие от `ProcessEngine` (который управляет *внешними* объектами по YAML-шаблонам), `StateMachineService` - это сам автомат: он хранит своё состояние, принимает сообщения в очередь и обрабатывает их.

Ключевые возможности:
- **Очередь сообщений (FIFO)** - сообщения (`Message`) добавляются через `Enqueue` и обрабатываются по порядку;
- **Обработчики событий** - `RegisterHandler`, выполняют логику и могут менять данные (`Data`);
- **Переходы** - `AddTransition`, срабатывают при обработке сообщения;
- **Динамическая конфигурация** - состояния, переходы и обработчики можно добавлять когда угодно, даже после старта;
- **Логирование** - callback `Action<string>`, пишет что произошло: состояния, очередь, изменения данных.

Обработчик и переход работают независимо. Обработчик делает логику, переход меняет состояние. Могут работать вместе, по отдельности или не быть вовсе.

### 6.2 Диаграмма классов

```mermaid
classDiagram
    class StateMachineService {
        +string? CurrentState
        +int QueueCount
        +IReadOnlyCollection~string~ States
        +Dictionary~string, object?~ Data
        +AddState(stateId)
        +SetInitialState(stateId)
        +AddTransition(from, eventId, to)
        +RegisterHandler(eventId, handler)
        +Enqueue(message)
        +ProcessNext() bool
        +ProcessAll() int
    }
    class Message {
        +string Event
        +object? Data
        +Message(event, data?)
    }

    StateMachineService "1" o-- "*" Message : очередь
    StateMachineService --> Message : обрабатывает
```

### 6.3 Пример использования

```csharp
var svc = new StateMachineService(msg => Console.WriteLine(msg));

// Конфигурация автомата
svc.AddState("idle");
svc.AddState("working");
svc.AddState("done");
svc.SetInitialState("idle");
svc.AddTransition("idle", "start", "working");
svc.AddTransition("working", "finish", "done");

// Обработчики меняют данные сервиса
svc.RegisterHandler("start", msg =>
{
    svc.Data["assignee"] = "ivan";
    svc.Data["progress"] = "в работе";
});
svc.RegisterHandler("finish", msg =>
{
    svc.Data["progress"] = "завершено";
    svc.Data["result"] = "success";
});

// Отправка и обработка сообщений
svc.Enqueue(new Message("start"));
svc.Enqueue(new Message("finish"));
svc.ProcessAll();
// Состояние: "done", Data: {assignee=ivan, progress=завершено, result=success}
```

## 7. Задание 3-1-2: Взаимодействие процессов

### 7.1 Постановка задачи

Расширение движка ProcessEngine средствами координации нескольких процессов:
- **Именованные связи (links)** — направленные связи между объектами (имя связи → список id)
- **Предикаты по связанным процессам** — проверка state/last_action связанных объектов (aggregate: all/any)
- **События (emit/on_event)** — автоматические переходы при изменении связанных объектов
- **Расширенный аудит-лог** — Id, TriggeredBy (трассировка), EventName, SourceObject

### 7.2 Предметная область

Демо-сценарий: Заказ + Проверка заказчика + Уведомление.

**Классы:**

| Класс | Параметры |
|-------|-----------|
| Заказ (order) | designation (string), amount (int, 1-100000) |
| Фирма (company) | name (string) |
| Уведомление (notification) | text (string) |

**Роли и пользователи:**

| Пользователь | Роль | Работает с |
|---|---|---|
| Менеджер А. (manager-1) | manager | Заказы, Уведомления |
| Проверяющий Б. (inspector-1) | inspector | Фирмы |

**Объекты и связи:**

| Объект | Класс | Связи |
|--------|-------|-------|
| order-1 | order | customer → [company-1], watchers → [notification-1] |
| order-2 | order | customer → [company-1, company-2] |
| company-1 | company | orders → [order-1] |
| company-2 | company | orders → [order-1] |
| notification-1 | notification | orders → [order-1] |

### 7.3 Шаблоны процессов

**Жизненный цикл заказа (order_lifecycle):**

```mermaid
stateDiagram-v2
    state "Подготовка" as preparing
    state "Готов к подтверждению" as ready
    state "Подтверждён" as confirmed

    [*] --> preparing : start
    preparing --> ready : submit [amount_valid AND customer_verified AND customer_approved]
    preparing --> ready : quick_submit [amount_valid AND any_customer_verified]
    ready --> confirmed : confirm [amount_valid AND customer_verified AND customer_approved]
    ready --> confirmed : finalize [customer_not_checking]
    ready --> preparing : return
    ready --> preparing : on_event customer_changed [emit order_returned → watchers]
    confirmed --> [*]
```

| Переход | Условие | Описание |
|---------|---------|----------|
| submit | amount_valid + customer_verified (all) + customer_approved (all) | ВСЕ заказчики проверены и одобрены |
| quick_submit | amount_valid + any_customer_verified (any) | ХОТЯ БЫ ОДИН заказчик проверен |
| confirm | то же что submit | Финальное подтверждение |
| finalize | customer_not_checking (all) | Все заказчики НЕ в checking |
| return | безусловный | Вернуть на доработку |
| on_event: customer_changed | автоматический | Возврат при изменении заказчика, каскадно шлёт order_returned |

**Проверка заказчика (company_lifecycle):**

```
Проверка (checking) ←→ Проверен (verified)
```
- approve: checking → verified (безусловный)
- revise: verified → checking (emit: `customer_changed → orders`)

**Уведомление (notification_lifecycle):**

```
Ожидает (pending) → Сработало (triggered)
```
- on_event: order_returned (pending → triggered, source: orders)

### 7.4 UML-диаграммы (3-1-2)

#### 7.4.1 Диаграммы состояний

**Жизненный цикл заказа (order_lifecycle):**

```mermaid
stateDiagram-v2
    state "Подготовка" as preparing
    state "Готов к подтверждению" as ready
    state "Подтверждён" as confirmed

    [*] --> preparing : start (manager)

    preparing --> ready : submit\n[amount_valid AND\ncustomer_verified(all) AND\ncustomer_approved(all)]
    preparing --> ready : quick_submit\n[amount_valid AND\nany_customer_verified(any)]

    ready --> confirmed : confirm\n[amount_valid AND\ncustomer_verified(all) AND\ncustomer_approved(all)]
    ready --> confirmed : finalize\n[customer_not_checking(all)]
    ready --> preparing : return
    ready --> preparing : «событие» customer_changed\n[emit order_returned → watchers]

    confirmed --> [*]
```

**Проверка заказчика (company_lifecycle):**

```mermaid
stateDiagram-v2
    state "Проверка" as checking
    state "Проверен" as verified

    [*] --> checking : start (inspector)

    checking --> verified : approve
    verified --> checking : revise\n[emit customer_changed → orders]
```

**Уведомление (notification_lifecycle):**

```mermaid
stateDiagram-v2
    state "Ожидает" as pending
    state "Сработало" as triggered

    [*] --> pending : start (manager)

    pending --> triggered : «событие» order_returned\n[source: orders]
```

**Взаимодействие процессов (общая схема):**

```mermaid
stateDiagram-v2
    direction LR

    state "order-1" as order {
        state "Подготовка" as o_prep
        state "Готов" as o_ready
        state "Подтверждён" as o_conf
        o_prep --> o_ready : submit/quick_submit
        o_ready --> o_conf : confirm/finalize
        o_ready --> o_prep : return / customer_changed
    }

    state "company-1" as company {
        state "Проверка" as c_check
        state "Проверен" as c_ver
        c_check --> c_ver : approve
        c_ver --> c_check : revise
    }

    state "notification-1" as notif {
        state "Ожидает" as n_pend
        state "Сработало" as n_trig
        n_pend --> n_trig : order_returned
    }

    company --> order : customer_changed
    order --> notif : order_returned
```

#### 7.4.2 Диаграмма последовательности — каскадное событие

Сценарий: заказ в состоянии `ready`, заказчик в `verified`. Инспектор выполняет `revise` → каскад событий.

```mermaid
sequenceDiagram
    participant I as Инспектор (inspector-1)
    participant PE as ProcessEngine
    participant C1 as company-1<br/>(verified)
    participant O1 as order-1<br/>(ready)
    participant N1 as notification-1<br/>(pending)
    participant Q as EventQueue
    participant AL as AuditLog

    I->>PE: Act("inspector-1", "company-1", "revise")
    PE->>C1: CurrentState = "checking"
    PE->>AL: Write(#7: revise, accepted, verified→checking)
    Note over PE: Transition.Emit: customer_changed → orders
    PE->>Q: Enqueue(customer_changed, src=company-1, target=order-1)

    Note over PE: ProcessEventQueue()

    PE->>Q: Dequeue()
    Q-->>PE: EventMessage(customer_changed → order-1)
    PE->>O1: Найти on_event: customer_changed, source: customer
    Note over PE: company-1 ∈ order-1.links["customer"] ✓
    PE->>O1: CurrentState = "preparing"
    PE->>AL: Write(#8: event customer_changed, system, accepted,<br/>ready→preparing, TriggeredBy=#7)
    Note over PE: Transition.Emit: order_returned → watchers
    PE->>Q: Enqueue(order_returned, src=order-1, target=notification-1)

    PE->>Q: Dequeue()
    Q-->>PE: EventMessage(order_returned → notification-1)
    PE->>N1: Найти on_event: order_returned, source: orders
    Note over PE: order-1 ∈ notification-1.links["orders"] ✓
    PE->>N1: CurrentState = "triggered"
    PE->>AL: Write(#9: event order_returned, system, accepted,<br/>pending→triggered, TriggeredBy=#8)

    Note over PE: Queue пуста → конец

    PE-->>I: OperationResult.Ok("Переход в 'checking'")
```

#### 7.4.3 Диаграмма последовательности — отказ по process-предикату

Сценарий: менеджер пытается подать заказ (submit), но заказчик ещё не проверен.

```mermaid
sequenceDiagram
    participant M as Менеджер (manager-1)
    participant PE as ProcessEngine
    participant OR as ObjectRegistry
    participant TR as TemplateRegistry
    participant CE as ConditionEvaluator
    participant O1 as order-1<br/>(preparing)
    participant C1 as company-1<br/>(checking)
    participant AL as AuditLog

    M->>PE: Act("manager-1", "order-1", "submit")
    PE->>OR: GetObject("order-1")
    OR-->>PE: {class: order, links: {customer: [company-1]}}
    PE->>TR: GetActingTemplate("order")
    TR-->>PE: order_lifecycle
    PE->>PE: Проверка роли: manager ∈ [manager] ✓
    Note over PE: Кандидат: preparing→ready по submit<br/>Condition: [[amount_valid, customer_verified, customer_approved]]

    PE->>CE: EvaluateCondition(...)
    CE->>CE: amount_valid: 5000 ∈ [1..100000] → true
    CE->>CE: customer_verified: process="customer"
    CE->>PE: GetProcess("company-1")
    PE-->>CE: {CurrentState: "checking"}
    Note over CE: checking ≠ verified → false
    CE-->>PE: false (конъюнкция ложна)

    Note over PE: 0 совпадений → отказ
    PE->>AL: Write(#4: submit, rejected,<br/>"Условие перехода не выполнено")
    PE-->>M: OperationResult.Fail("Условие перехода не выполнено")
```

### 7.5 Реализация в движке

**Именованные связи:** `ObjectDefinition.Links: Dictionary<string, List<string>>` — загружаются из YAML, сохраняются в ObjectRegistry.

**Process-предикаты:** `PredicateDefinition` с полями Process (имя связи), Field (state | last_action), Operator (= | !=), Value, Aggregate (all | any). Пустая связь → false. Незапущенный процесс → false.

**События:** При успешном переходе с `Emit` движок помещает `EventMessage` в очередь для каждого объекта из указанной связи. Получатель ищет `on_event`-переход, проверяет Source (связь допустимых отправителей) и Condition. Событийные переходы не проверяют роли и не обновляют LastAction. Каскадные события добавляются в конец очереди.

**Расширенный лог:** Событийные записи имеют `User="system"`, `TriggeredBy` содержит Id породившей записи. По цепочке TriggeredBy можно проследить от команды пользователя ко всем порождённым событиям.

### 7.6 Blazor UI (TaskTracker.Web)

Веб-интерфейс адаптирован для работы с несколькими шаблонами:

- **ProcessEngineService** загружает все `*_lifecycle.yaml` из Data/; `Templates` (список), `TemplateRegistry` (поиск по классу)
- **Шаблоны процессов** — карточка показывает все загруженные шаблоны с подклассами (Баг, Фича → Задача)
- **Таблица объектов** — колонки: ID, Класс, Параметры, **Связи** (links бейджами), Состояние (из правильного шаблона), Действия (без on_event)
- **Создание объекта** — поле для ввода links (формат: `имя_связи: id1, id2`)
- **Аудит-лог** — колонки: #Id, **TriggeredBy** (кликабельный badge), **Событие**, **Источник**, Команда, Пользователь, Объект, Результат, До, После, Причина
- **Фильтр лога** — Все / Команды / События; событийные записи подсвечены голубым

### 7.7 Демо-сценарий

Подробная пошаговая инструкция по демонстрации — см. `src/TaskTracker.Web/DEMO_3-1-2.md`.

Краткий порядок:
1. **Запустить** процессы: company-1 (inspector-1), order-1 (manager-1), notification-1 (manager-1)
2. **submit** у order-1 → ОТКАЗ (company-1 ещё не verified)
3. **approve** у company-1 → company-1 = verified
4. **submit** у order-1 → УСПЕХ (order-1 = ready)
5. **revise** у company-1 → каскад: company-1 → checking, событие customer_changed → order-1 возвращается в preparing, событие order_returned → notification-1 переходит в triggered
6. Повторно **approve** company-1, **submit** и **confirm** order-1 → финал

В аудит-логе видна полная цепочка причинности через TriggeredBy.

## 8. Тестирование

Всего 61 тест на xUnit (20 ProcessEngine + 19 StateMachineService + 10 Interaction + 12 TOR).

### 8.1 Тесты ProcessEngine (20 сценариев)

| Категория | Сценарии | Количество |
|-----------|----------|-----------|
| Полный жизненный цикл | Быстрый трек task-1 -> done (минуя тестирование), обычный путь task-normal -> testing -> done | 2 |
| Возвраты | Reject из ревью -> разработка, повторная отправка на ревью | 1 |
| Проверка ролей | Действие без роли, запуск процесса без роли | 2 |
| Условия ДНФ | Нет описания -> start_dev отклонён, ДНФ OR-ветки обе истинны | 2 |
| Наследование классов | Баг: priority max=3 (сужен), фича наследует + добавляет story_points | 2 |
| Default-значения | task-minimal: priority=3, estimated_hours=8 из default | 1 |
| Явный null не заменяется default | task-explicit-null: priority=null при default=3 | 1 |
| Аудит-лог | Записи успехов и отказов с корректными полями | 1 |
| Отказ не меняет состояние | Неуспешное действие оставляет состояние прежним | 1 |
| Повторный запуск | Запуск процесса дважды -> отклонён | 1 |
| Конечное состояние | Действие в cancelled -> отклонено | 1 |
| Предикат класса | IsOfClass: bug -> task (true), task -> bug (false) | 1 |
| Наследование шаблонов | Подклассы bug/feature наследуют шаблон task, полный жизненный цикл бага | 2 |
| Несуществующий объект | Запуск для несуществующего объекта -> отклонён | 1 |
| Неоднозначность шаблона | Два перехода с выполненными условиями -> ошибка | 1 |

### 8.2 Тесты StateMachineService (19 сценариев)

| Категория | Сценарии | Количество |
|-----------|----------|-----------|
| Регистрация состояний | Добавление, дубликат выбрасывает исключение | 2 |
| Начальное состояние | Установка, попытка установить несуществующее | 2 |
| Переходы | Недопустимое исходное/целевое состояние | 2 |
| Обработка с обработчиком | Обработчик + переход, обработчик без перехода | 2 |
| Обработка без обработчика | Переход без обработчика, пустая очередь | 2 |
| ProcessAll | Несколько сообщений подряд, пустая очередь | 2 |
| Данные сообщения | Обработчик получает Data и пишет в хранилище | 1 |
| Неизвестное событие | Состояние не меняется | 1 |
| Динамическая конфигурация | Добавление состояний/переходов/обработчиков в рантайме | 2 |
| Очередь FIFO | Порядок обработки совпадает с порядком добавления | 1 |
| Счётчик очереди | QueueCount корректно отражает размер | 1 |
| Замена обработчика | Повторная регистрация заменяет предыдущий | 1 |

Логи тестов пишутся в `bin/Debug/net9.0/service-tests.log` с разделителями `--- Тест N ---` и описанием каждого шага.

### 8.3 Тесты взаимодействия процессов (5 сценариев, 3-1-2)

| Сценарий | Описание |
|----------|----------|
| Отказ зависимого перехода | submit отклонён, пока связанный company не в verified |
| Успех после изменения связанного | После approve у company submit проходит |
| Порождение события | revise у company → customer_changed → order возвращается в preparing |
| Отсутствие событий при отказе | Отклонённый переход не порождает событий |
| Отказ доставки незапущенному | Событие к незапущенному получателю → rejected, источник НЕ откатывается |
| Трассировка лога | TriggeredBy связывает команду с порождёнными событиями |

Запуск:

```
dotnet test src/TaskTracker.ProcessEngine.Tests
```

## 9. Сборка и запуск

**Требования**: .NET SDK 9.0

```bash
# Сборка
dotnet build

# Запуск тестов
dotnet test src/TaskTracker.ProcessEngine.Tests

# Запуск тестов с подробным выводом
dotnet test src/TaskTracker.ProcessEngine.Tests --verbosity normal

# Запуск веб-интерфейса (Blazor Server GUI)
dotnet run --project src/TaskTracker.Web
# URL выводится в консоли (по умолчанию http://localhost:5000)
```

После запуска тестов лог StateMachineService доступен по пути:
```
src/TaskTracker.ProcessEngine.Tests/bin/Debug/net9.0/service-tests.log
```

Зависимости: YamlDotNet (парсинг YAML) и xUnit (тесты). Ставятся через NuGet при сборке.

## 10. Задание 3-2: Общецелевые механизмы движка (Вариант 1 — ТОиР ИВЛ)

### 10.1 Постановка задачи

Расширение движка ProcessEngine 4 доменно-независимыми механизмами:
- **Метаданные команд (command metadata)** — произвольные key-value при Start, Act, EditParameter
- **Пер-переходные роли (per-transition roles)** — ограничение ролей на уровне конкретного перехода
- **Предикаты по параметрам связанных объектов (linked parameter predicates)** — проверка параметров связанных объектов
- **Валидация композиции (composition validation)** — проверка единственного владельца при загрузке

### 10.2 Предметная область: медтехника ИВЛ

#### Классы объектов (иерархия)

| Класс | Родитель | Собственные параметры | Допуски |
|-------|----------|----------------------|---------|
| Аппарат ИВЛ (ventilator) | — | model (string), manufacturer (string), year (int), serial_number (string), location (string), volume_deviation (decimal) | composition_links: [sensors, batteries] |
| ИВЛ стационарный (stationary_ventilator) | ventilator | volume_deviation (переопределён) | max: 10.0 |
| ИВЛ портативный (portable_ventilator) | ventilator | volume_deviation (переопределён) | max: 15.0 |
| Датчик кислорода (oxygen_sensor) | — | measurement_error (decimal) | max: 3.0 |
| Блок АКБ (battery) | — | residual_capacity (decimal) | min: 80.0 |

#### Роли и пользователи

| Пользователь | ID | Роли |
|---|---|---|
| Громов Д. А. | gromov | engineer |
| Титов Р. О. | titov | engineer |
| Лебедева М. С. | lebedeva | clinic_rep |
| Соколова Н. П. | sokolova | clinic_rep |
| Карпов В. Н. | karpov | clinic_rep |

#### Объекты и связи

| Объект | Класс | Связи |
|--------|-------|-------|
| ivl-4012 | stationary_ventilator | sensors → [dk-11], batteries → [bp-04] |
| ivl-4087 | stationary_ventilator | sensors → [dk-18], batteries → [bp-08] |
| ivl-5108 | portable_ventilator | sensors → [dk-25], batteries → [bp-19] |
| dk-11, dk-18, dk-25 | oxygen_sensor | owner → [соответствующий ИВЛ] |
| bp-04, bp-08, bp-19 | battery | owner → [соответствующий ИВЛ] |

### 10.3 Жизненные циклы ТОР

#### Аппарат ИВЛ (ventilator_lifecycle)

```mermaid
stateDiagram-v2
    state "В эксплуатации" as operating
    state "Проведение ТО" as maintenance
    state "Приёмка" as acceptance
    state "Выведен из эксплуатации" as decommissioned

    [*] --> operating : start (engineer, clinic_rep)

    operating --> maintenance : start_maintenance [roles: engineer]\nemit: start_maintenance → sensors, batteries
    maintenance --> acceptance : complete_work (engineer)
    acceptance --> operating : accept_work (clinic_rep)\n[volume_ok AND sensors_serviceable\nAND batteries_serviceable\nAND sensors_error_ok\nAND batteries_capacity_ok]
    acceptance --> maintenance : return_to_service (clinic_rep)
    operating --> decommissioned : decommission [roles: clinic_rep]
    operating --> maintenance : «событие» component_fault\n(от sensors или batteries)\nemit: start_maintenance → sensors, batteries

    decommissioned --> [*]
```

**Предикаты приёмки (accept_work):**

| Предикат | Тип | Описание |
|----------|-----|----------|
| volume_ok | parameter, in_range | volume_deviation в допуске класса |
| sensors_serviceable | process, state = serviceable, all | Все датчики исправны |
| batteries_serviceable | process, state = serviceable, all | Все АКБ исправны |
| sensors_error_ok | linked parameter, measurement_error in_range, all | Погрешность датчиков в допуске |
| batteries_capacity_ok | linked parameter, residual_capacity in_range, all | Ёмкость АКБ в допуске |

#### Датчик кислорода (sensor_lifecycle)

```mermaid
stateDiagram-v2
    state "Датчик исправен" as serviceable
    state "Неисправен" as fault
    state "Калибровка" as calibration

    [*] --> serviceable : start (engineer)

    serviceable --> fault : detect_fault\nemit: component_fault → owner
    calibration --> serviceable : calibrate\n[error_ok: measurement_error in_range]
    serviceable --> calibration : «событие» start_maintenance (от owner)
    fault --> calibration : «событие» start_maintenance (от owner)
```

#### АКБ (battery_lifecycle)

```mermaid
stateDiagram-v2
    state "АКБ исправен" as serviceable
    state "Неисправен" as fault
    state "Тестирование" as testing

    [*] --> serviceable : start (engineer)

    serviceable --> fault : detect_fault\nemit: component_fault → owner
    testing --> serviceable : confirm_test\n[capacity_ok: residual_capacity in_range]
    serviceable --> testing : «событие» start_maintenance (от owner)
    fault --> testing : «событие» start_maintenance (от owner)
```

### 10.4 Реализация 4 механизмов

#### 1. Метаданные команд

Start, Act, EditParameter принимают `Dictionary<string, object?>? metadata`. AuditLogEntry хранит `Metadata` (JSON, сериализуется с `WhenWritingNull`).

#### 2. Пер-переходные роли

`TransitionDefinition.Roles` — необязательный список ролей. Если задан — переход доступен только этим ролям, state.Roles игнорируется. Если не задан — fallback к state.Roles.

Пример из ventilator_lifecycle:
- `start_maintenance`: roles = [engineer] — только инженер может начать ТО
- `decommission`: roles = [clinic_rep] — только представитель клиники может вывести из эксплуатации
- `complete_work`: без roles — fallback к state.Roles = [engineer]

#### 3. Предикаты по параметрам связанных объектов

`PredicateDefinition` с полями Process (имя связи) + Parameter (id параметра). Операторы: in_range, =, !=, <, <=, >, >=, filled. Агрегатор: all / any.

Пример: `sensors_error_ok` — проверяет measurement_error у всех датчиков по связи sensors.

#### 4. Валидация композиции

`ObjectClassDefinition.CompositionLinks` — список имён связей (наследуется). ObjectRegistry.Load проверяет: каждый объект-цель композиционных связей принадлежит ровно одному владельцу.

Пример: ventilator.composition_links = [sensors, batteries] → dk-11 может быть только у одного ИВЛ.

### 10.5 Blazor UI для ТОР

UI расширен для интерактивного тестирования сценария:

- **Иерархическая таблица** — аппараты ИВЛ как родители, датчики/АКБ с отступом `└` (группировка по связи `owner`)
- **Per-transition roles в UI** — `GetAvailableActionsForUser` фильтрует действия по ролям пользователя
- **Модальное окно метаданных** — дата, вид работ, замечания, запчасти + произвольные поля
- **Валидация параметров** — тип (integer/decimal) и диапазон (min/max) на клиенте
- **Расширенный аудит-лог** — цвета: accepted (зелёный), rejected (оранжевый), error (красный), события (голубой)
- **Раскрываемые метаданные** — клик на badges → полный список key-value

### 10.6 Тесты 3-2 (12 сценариев)

| Сценарий | Описание |
|----------|----------|
| JournalScenario_FiveEntries | 5 записей журнала ТО по образцу ГОСТ с каскадными событиями и метаданными |
| Metadata_PresentInLog | Метаданные сохраняются в аудит-логе |
| Metadata_AbsentWhenNotProvided | Без метаданных поле null |
| PerTransitionRoles_EngineerAllowed | Инженер может начать ТО (roles: [engineer]) |
| PerTransitionRoles_ClinicRepRejected | Представитель клиники НЕ может начать ТО |
| PerTransitionRoles_FallbackToStateRoles | Без roles у перехода → fallback к state.Roles |
| LinkedParameterPredicate_InRange_AcceptWorkSucceeds | Параметры в допуске → приёмка проходит |
| LinkedParameterPredicate_OutOfRange_AcceptWorkRejected | Параметр за допуском → приёмка отклонена |
| LinkedParameterPredicate_AnyAggregate | Агрегатор any: достаточно одного |
| LinkedParameterPredicate_OperatorAndValue | Оператор = и конкретное значение |
| CompositionValidation_SharedOwnership_Throws | Общий дочерний объект → исключение при загрузке |
| CompositionValidation_UniqueOwnership_NoThrow | Уникальные владельцы → загрузка проходит |

### 10.7 Демо-сценарий

Подробная пошаговая инструкция — см. `src/TaskTracker.Web/DEMO_3-2.md`.
