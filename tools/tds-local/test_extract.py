import unittest

from extract import checked_rows, classify, extract


class LocalExtractionTests(unittest.TestCase):
    def test_original_values_and_ambiguous_limits(self):
        data = "Purity    ≥99%\nDensity    4.0    6.0\nColor    White".encode()
        result = extract(data, ".txt")
        accepted, review = checked_rows(result)
        self.assertEqual([(r[0], r[1]) for r in accepted], [("Purity", "≥99%"), ("Color", "White")])
        self.assertEqual(review, [["line 2", "Density    4.0    6.0"]])

    def test_parallel_columns_and_split_inequality(self):
        data = "Appearance: White    Odor: None\nDensity [g/ml]    <    1.0    DIN EN ISO 1234".encode()
        accepted, review = checked_rows(extract(data, ".txt"))
        self.assertFalse(review)
        self.assertEqual({(r[0], r[1]) for r in accepted}, {
            ("Appearance", "White"), ("Odor", "None"), ("Density [g/ml]", "< 1.0")})

    def test_classification_distinguishes_filename_from_source_title(self):
        self.assertEqual(classify("TDS-x.pdf", "SAFETY DATA SHEET"), ("SDS", "title"))
        self.assertEqual(classify("TDS-x.pdf", ""), ("TDS", "filename"))
        self.assertEqual(classify("x.pdf", ""), ("Unknown", "unconfirmed"))

    def test_unknown_layout_does_not_manufacture_values(self):
        rows, _ = checked_rows(extract(b"form an explosive mixture if released    Local or", ".txt"))
        self.assertEqual(rows, [])


if __name__ == "__main__":
    unittest.main()
