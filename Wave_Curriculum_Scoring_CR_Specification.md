# 📋 وثيقة توصيف المتطلبات الفنية (CR Specification)
## نظام الويفات التدريبية التفاعلي: الكاتيجوريز الديناميكية، امتحانات الفاينال المتدرجة، الخلطة التراكمية، وقواعد الشهادات المخصصة

- **الجهة المطورة:** Eltarshouby Academy - Engineering & Academic Systems
- **رقم الإصدار:** v1.0 (Ready for Review)
- **تاريخ التوثيق:** 5 نوفمبر 2026
- **الحالة:** مُقترح للدراسة والمراجعة والاعتماد (RFC - Ready for Review)
- **الموجه إليهم:** فريق تحليل النظم والمعمارية البرمجية (Systems Analysis & Architecture Team)

---

## 1. الملخص التنفيذي والأهداف (Executive Summary & Scope)

الهدف من هذا التعديل هو تحويل هيكل الويف التدريبي (`Training Wave`) من نموذج ثابت إلى **نظام تدريبي وهيكلي ديناميكي 100% (Fully Dynamic Hierarchical Curriculum)**، بحيث يمتلك مسؤول النظام (Admin) كامل الصلاحية في التحكم في:
1. **تحديد مسارات وتصنيفات الويف (Wave Categories):** بدون أي تقييد بعدد ثابت (مثل: Cosmo, Medical, Soft Skills, System, Insurance, Customer Service ... إلخ).
2. **شجرة المحاضرات والكويزات (Lectures & Quizzes):** ربط كل تصنيف بمحاضراته، وكل محاضرة بكويز مستقل بدرجته وأسئلته.
3. **امتحانات الفاينال المتدرجة (Tiered Finals):**
   - **Category Final Exam:** امتحان فاينال خاص بكل تصنيف، يتم توليد أسئلته عشوائياً من بنك أسئلة كويزات محاضرات هذا التصنيف.
   - **Wave Final Exam:** امتحان فاينال شامل للويف بالكامل يغطي جميع التصنيفات.
4. **محرك احتساب الدرجات التراكمي الموزون (Blended Weighted Scoring Engine):** خلطة درجات مركبة يحدد الأدمن أوزانها بحرية (كويزات المحاضرات + فاينال التصنيفات + فاينال الويف + التكليفات Assignments).
5. **محرك شرائح التقييم والشهادات المخصص (Dynamic Grade Bands & Certification Engine):** إمكانية تحديد شروط منح الشهادة (`Certification Code`) وربط الحالات (`Status`) بنسب مئوية يحددها الأدمن بحرية.

---

## 2. الهيكلية التدريبية الهرمية (Curriculum Hierarchy)

```mermaid
graph TD
    W[Training Wave - الويف التدريبي] --> C1[Category 1: Cosmo]
    W --> C2[Category 2: Medical]
    W --> C3[Category 3: Soft Skills]
    W --> CX[Category N: ديناميكي بدون حد]

    subgraph "مسار الكاتيجوري (Category Level)"
        C1 --> L1[محاضرة 1: Skincare 1]
        C1 --> L2[محاضرة 2: Skincare 2]
        C1 --> L3[محاضرة 3: Haircare]
        
        L1 --> Q1[Quiz 1 - كويز المحاضرة]
        L2 --> Q2[Quiz 2 - كويز المحاضرة]
        L3 --> Q3[Quiz 3 - كويز المحاضرة]
        
        Q1 -.-> QB[Category Question Bank<br/>مخزن أسئلة الكويزات]
        Q2 -.-> QB
        Q3 -.-> QB
        
        QB ==> CF1[Category Final Exam<br/>فاينال التصنيف - سحب عشوائي]
    end

    subgraph "مستوى الويف الشامل (Wave Level)"
        CF1 ==> WF[Wave Final Exam<br/>فاينال الويف الشامل]
        C2 ==> WF
        C3 ==> WF
        
        A[Assignments Engine<br/>محرك التكليفات والواجبات]
    end

    subgraph "محرك التقييم النهائي (Final Weighted Evaluation)"
        Q1 & Q2 & Q3 --> CALC[Blended Weighted Engine<br/>محرك الخلطة التراكمي]
        CF1 --> CALC
        WF --> CALC
        A --> CALC
        
        CALC --> RES[النسبة المئوية الإجمالية Final Score %]
        RES --> GB{Grade Bands Rules<br/>شرائح التقييم والشهادات}
        GB --> S1[Status: Needs Training / لم يجتز]
        GB --> S2[Status: Fair / مقبول]
        GB --> S3[Status: Good / جيد]
        GB --> S4[Status: Excellent + 🎓 Certification Code]
    end
```

### مستويات الهيكل:
1. **المستوى 1 - Training Wave (الويف التدريبي):** الدورة التدريبية ككل، وتاريخها، وإعدادات الأوزان والشهادات.
2. **المستوى 2 - Mapped Categories (تصنيفات الويف):** مسارات مستقلة تضاف للويف بدون سقف، كل مسار له وزنه وفاينال خاص به.
3. **المستوى 3 - Lecture Topics (المحاضرات):** موضوعات ومحاضرات المسار، ولكل منها تاريخ ومحتوى وكويز.
4. **المستوى 4 - Quizzes & Finals (التقييمات):**
   - **Quiz:** كويز المحاضرة المستقل.
   - **Category Final:** فاينال المسار بسحب عشوائي من كويزاته.
   - **Wave Final:** فاينال الويف الشامل لكل الكاتيجوريز.

---

## 3. محرك احتساب الدرجات الموزون (Blended Weighted Scoring Engine)

تُحسب النتيجة النهائية للطالب بالمعادلة التالية:

$$\text{Final Wave Score \%} = (P_Q \times W_Q) + (P_{CF} \times W_{CF}) + (P_{WF} \times W_{WF}) + (P_A \times W_A)$$

### مكونات المعادلة:
- $P_Q$: متوسط النسب المئوية لكافة كويزات المحاضرات.
- $P_{CF}$: متوسط درجات الطالب في امتحانات فاينال الكاتيجوريز.
- $P_{WF}$: النسبة المئوية المحققة في امتحان الويف الشامل.
- $P_A$: متوسط درجات التكليفات والواجبات المعتمدة (Assignments).
- $W_Q, W_{CF}, W_{WF}, W_A$: الأوزان المئوية التي يحددها الأدمن بحرية (مجموعها = 100%).

### جدول توزيع الأوزان الافتراضي القابل للتخصيص:

| المكون (Assessment Component) | الوزن الافتراضي المقترح | طريقة الاحتساب البرمجية | صلاحية التحكم |
| :--- | :---: | :--- | :---: |
| **كويزات المحاضرات (Lecture Quizzes)** | **20%** | متوسط النسب المئوية لكافة كويزات المحاضرات. | أدمن (0% - 100%) |
| **فاينال الكاتيجوريز (Category Finals)** | **30%** | متوسط درجات امتحانات الفاينال لكل كاتيجوري. | أدمن (0% - 100%) |
| **فاينال الويف الشامل (Wave Final Exam)** | **35%** | النسبة المئوية المحققة في امتحان الويف الشامل. | أدمن (0% - 100%) |
| **التكليفات والواجبات (Assignments)** | **15%** | متوسط تقييمات الواجبات والتكليفات المعتمدة. | أدمن (0% - 100%) |
| **المجموع الإجمالي** | **100%** | تحقق برمجي أن المجموع = 100% بالضبط. | إلزامي |

---

## 4. محرك شرائح التقييم وإصدار الشهادات (Dynamic Grade Bands & Certification)

يمتلك الأدمن جدولاً قابلاً للضبط لتحديد الشرائح، المسميات، الألوان، واستحقاق كود الشهادة:

| شريحة النسبة (Score Range) | المسمى العربي (Status Ar) | المسمى الإنجليزي (Status En) | لون الـ Badge | استحقاق كود الشهادة (Certification Code) |
| :---: | :---: | :---: | :---: | :---: |
| **0% إلى أقل من 50%** | إعادة تدريب / لم يجتز | Needs Retraining | أحمر (Rose) | ❌ لا (Null) |
| **50% إلى 59.9%** | مقبول | Fair / Acceptable | برتقالي (Amber) | ❌ لا (أو حسب رغبة الأدمن) |
| **60% إلى 74.9%** | جيد | Good | أزرق (Sky) | ✅ **يُصدر كود شهادة رسمي** |
| **75% إلى 84.9%** | جيد جداً | Very Good | بنفسجي (Purple) | ✅ **يُصدر كود شهادة رسمي** |
| **85% إلى 100%** | ممتاز مع مرتبة الشرف | Excellent with Honors | أخضر (Emerald) | ✅ **يُصدر كود شهادة مع مرتبة الشرف** |

---

## 5. آلية توليد أسئلة الفاينال العشوائية (Exam Generation Mechanics)

1. **بنك أسئلة الكويزات الدورية (Quiz Bank):**
   - ترتبط أسئلة كل كويز بالمحاضرة (`TopicId`) والتصنيف (`CategoryId`).
2. **توليد فاينال الكاتيجوري (Category Final Auto-Pull):**
   - يقوم النظام بسحب أسئلة عشوائية (`ORDER BY NEWID()`) من مخزن كويزات المحاضرات المنضوية تحت هذه الكاتيجوري فقط، مع تطبيق قواعد الصعوبة المحددة (مثلاً: 20 سهل، 15 متوسط، 5 صلب = 40 سؤالاً)، مع استبعاد التكرار (`DISTINCT`).
3. **توليد فاينال الويف الشامل (Wave Final Cross-Category Pull):**
   - يتم تقسيم كوتة أسئلة فاينال الويف عبر سحب نسب متساوية أو موزونة من كل كاتيجوري من الكاتيجوريز المشاركة في الويف.

---

## 6. المخطط المقترح لقاعدة البيانات (Database Schema Blueprint)

```sql
-- 1. جدول ربط الويف بالكاتيجوريز التابعة له بدون حد أقصى
CREATE TABLE dbo.WaveCategoryMappings (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    WaveId INT NOT NULL REFERENCES TrainingWaves(Id),
    CategoryId INT NOT NULL REFERENCES Categories(Id),
    CategoryFinalExamId INT NULL REFERENCES Exams(Id),
    OrderIndex INT DEFAULT 1,
    CreatedAt DATETIME DEFAULT GETDATE()
);

-- 2. جدول محاضرات كل كاتيجوري في الويف
CREATE TABLE dbo.WaveLectures (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    WaveCategoryMappingId INT NOT NULL REFERENCES WaveCategoryMappings(Id),
    TopicId INT NOT NULL, -- مربوط بـ LectureTopics
    QuizExamId INT NULL REFERENCES Exams(Id),
    LectureOrder INT DEFAULT 1,
    LectureDate DATETIME NULL
);

-- 3. جدول ضبط أوزان الخلطة لكل ويف (Scoring Weights Config)
CREATE TABLE dbo.WaveScoreWeights (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    WaveId INT NOT NULL UNIQUE REFERENCES TrainingWaves(Id),
    QuizzesWeight DECIMAL(5,2) DEFAULT 20.00,        -- 20%
    CategoryFinalsWeight DECIMAL(5,2) DEFAULT 30.00, -- 30%
    WaveFinalWeight DECIMAL(5,2) DEFAULT 35.00,      -- 35%
    AssignmentsWeight DECIMAL(5,2) DEFAULT 15.00,    -- 15%
    UpdatedAt DATETIME DEFAULT GETDATE()
);

-- 4. جدول شرائح الدرجات وقواعد الشهادات لكل ويف (Grade Bands)
CREATE TABLE dbo.WaveGradeBands (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    WaveId INT NOT NULL REFERENCES TrainingWaves(Id),
    MinPercentage DECIMAL(5,2) NOT NULL,
    MaxPercentage DECIMAL(5,2) NOT NULL,
    StatusTitleAr NVARCHAR(100) NOT NULL,
    StatusTitleEn NVARCHAR(100) NOT NULL,
    BadgeColor VARCHAR(50) DEFAULT 'blue',
    IsCertificateEligible BIT DEFAULT 0,
    OrderIndex INT DEFAULT 1
);
```

---

## 7. واجهات ولوحات تحكم الأدمن المطلوبة (Admin Control Panels)

1. **لوحة منشئ هيكل الويف (Wave Curriculum Builder):**
   - اختيار الويف.
   - إضافة/حذف الكاتيجوريز وترتيبها.
   - إضافة المحاضرات تحت كل كاتيجوري وربط كل محاضرة بكويز.
   - زر لتوليد فاينال الكاتيجوري بنقرة واحدة من مخزن كويزاتها.
2. **لوحة ضبط أوزان الخلطة (Scoring Weights Sliders):**
   - أشرطة ضبط تفاعلية للأربعة بنود (كويزات، فاينال كاتيجوريز، فاينال ويف، تكليفات) مع مؤشر ملون ينبه الأدمن فورياً إذا لم يكن المجموع 100%.
3. **لوحة إدارة شرائح التقييم والشهادات (Grade Bands Setup):**
   - جدول ديناميكي يضيف فيه الأدمن الشرائح مع المسميات والألوان وتحديد من يستحق الشهادة.
4. **سجل الدرجات الشامل (Master Gradebook & Cert Roster):**
   - جدول تفاعلي يعرض تفصيلة درجات كل طالب في كل مرحلة، والنسبة المئوية النهائية الموزونة، والحالة، وكود الشهادة مع تصدير Excel فوري.

---

## 8. نقاط فنية مطروحة للمناقشة والاعتماد مع فريق التحليل (Questions for Analysis Team)

1. **الغياب عن كويز المحاضرة:** في حال لم يحضر الطالب كويز إحدى المحاضرات، هل يتم احتسابها كـ صفر (0%) ويقل متوسط الكويزات، أم هل هناك آلية "عذر مقبول" تستثني الكويز من المقام؟
2. **إعادة المحاولات (Retakes):** في حال سمح النظام بمحاولتين لكويز المحاضرة أو الفاينال، هل تحتسب المحاولة الأخيرة (Latest Attempt) أم المحاولة الأعلى (Best Attempt) في الخلطة؟
3. **كود الشهادة (Certification Code):** هل كود الشهادة يولد آلياً بصيغة مسلسلة (مثل: `CERT-W15-2026-XXXX`)، وهل ترغبون في إمكانية تخصيص الـ Prefix الخاص بالشهادة من إعدادات الويف؟
4. **نطاق التكليفات (Assignments Scope):** هل التكليفات تكون عامة على الويف ككل، أم مرتبطة بكل كاتيجوري على حدة لتكون جزءاً من تقييم الكاتيجوري نفسها؟
