"""Use the Silero venv. No model, playback, microphone or network needed."""
from pathlib import Path
import runpy
import unittest


renderer = runpy.run_path(str(Path(__file__).resolve().parents[2] / "scripts" / "render-nika-voice.py"))
spoken = renderer["russian_numbers"]
parts = renderer["speech_parts"]


class RussianNumbers(unittest.TestCase):
    def test_examples(self):
        examples = {
            "Сейчас 21:05.": "Сейчас двадцать один ноль пять.",
            "В 08:00": "В восемь ровно",
            "В 00:00": "В полночь",
            "Через 00:01:01": "Через одну минуту и одну секунду",
            "Напомню через 1 минуту и 2 секунды.": "Напомню через одну минуту и две секунды.",
            "Через 1 ч 1 мин 1 сек": "Через один час одну минуту одну секунду",
            "Осталась 21 минута": "Осталась двадцать одна минута",
            "Через 22 мин": "Через двадцать две минуты",
            "Прошло 11 сек": "Прошло одиннадцать секунд",
            "Заряд 15,5%.": "Заряд пятнадцать с половиной процентов.",
            "0,5%": "полпроцента",
            "−1.5 %": "минус полтора процента",
            "1,5 мин": "полторы минуты",
            "0,05%": "ноль целых пять сотых процента",
            "1,25 км": "одна целая двадцать пять сотых километра",
            "до 21%": "до двадцати одного процента",
            "−1°C": "минус один градус по Цельсию",
            "+2 °С": "плюс два градуса по Цельсию",
            "Цена 1 250 ₽.": "Цена тысяча двести пятьдесят рублей.",
            "1\u202f500\u00a0000": "один миллион пятьсот тысяч",
            "Сегодня 01.01.2027": "Сегодня первое января две тысячи двадцать седьмого года",
            "В 2024 году": "В две тысячи двадцать четвёртом году",
            "Код 0031": "Код ноль ноль три один",
            "Код: 4217": "Код: четыре два один семь",
            "2+2=4": "два плюс два равно четыре",
            "Я слушаю.": "Я слушаю.",
        }
        for raw, expected in examples.items():
            with self.subTest(raw=raw):
                self.assertEqual(spoken(raw), expected)

    def test_percent_endings(self):
        for ending, values in {"процент": (1, 21, 101), "процента": (2, 4, 33),
                               "процентов": (0, 5, 11, 12, 14, 100, 111, 114)}.items():
            for value in values:
                with self.subTest(value=value):
                    self.assertTrue(spoken(f"{value}%").endswith(" " + ending))

    def test_languages(self):
        self.assertEqual(parts("CPU at 25%, 30°C"), ["CPU at 25%, 30°C"])
        self.assertEqual(parts("На улице 2°C."), ["На улице 2° по Цельсию."])
        self.assertEqual(parts("Запускаю CS2."), ["Запускаю ", "CS2", "."])


if __name__ == "__main__":
    unittest.main()
