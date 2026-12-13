using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Styckkoll.Api;

public static class DemoSeed
{
    public static void Seed(string path)
    {
        using var db = Database.Open(path);
        using var transaction = db.BeginTransaction();
        using var check = db.CreateCommand();
        check.Transaction = transaction;
        check.CommandText = """
            SELECT (SELECT COUNT(*) FROM article) + (SELECT COUNT(*) FROM product) +
                   (SELECT COUNT(*) FROM source_document) + (SELECT COUNT(*) FROM settings) +
                   (SELECT COUNT(*) FROM sale) + (SELECT COUNT(*) FROM build) + (SELECT COUNT(*) FROM stock_count) +
                   (SELECT COUNT(*) FROM customer_invoice);
            """;
        if ((long)check.ExecuteScalar()! != 0)
            throw new InvalidOperationException("Demodata kräver en tom, separat databas.");

        void Execute(string sql, params (string Name, object Value)[] parameters)
        {
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach (var (name, value) in parameters)
                command.Parameters.AddWithValue(name, value);
            command.ExecuteNonQuery();
        }

        var today = DateOnly.FromDateTime(DateTime.Now);
        string Date(int days) => today.AddDays(days).ToString("yyyy-MM-dd");
        Execute("INSERT INTO settings(key,value) VALUES ('data_origin','demo'),('accounted_company_id','DEMO');");
        for (var i = 1; i <= 10; i++)
        {
            Execute("INSERT INTO article(id,name,unit,stocked) VALUES($id,$name,'st',1);",
                ("$id", i), ("$name", $"DEMO Material {i}"));
            Execute("INSERT INTO article_alias(supplier_key,pattern,article_id,factor) VALUES($supplier,$pattern,$id,'1');",
                ("$supplier", $"demo-supplier-{(i - 1) % 3 + 1}"), ("$pattern", $"DEMO Material {i}"), ("$id", i));
        }
        Execute("INSERT INTO product(id,name,list_price_sek,consume_on) VALUES(1,'DEMO Produkt','500','both');");
        Execute("INSERT INTO recipe(id,product_id,version) VALUES(1,1,1);");
        Execute("INSERT INTO recipe_line(recipe_id,article_id,quantity,waste_pct,included) VALUES(1,1,'180','5',1),(1,2,'2','0',1);");
        Execute("UPDATE recipe SET valid_from=$date WHERE id=1;", ("$date", Date(-100)));
        int[] articles = [1, 2, 3, 4, 5, 6, 1, 2];
        decimal[] prices = [1, 2, 3, 4, 5, 6, 1.2m, 3];
        for (var i = 0; i < articles.Length; i++)
        {
            var article = articles[i];
            var supplier = (article - 1) % 3 + 1;
            var price = prices[i];
            Execute("""
                INSERT INTO source_document(id,source,source_id,supplier_key,supplier_name,invoice_number,invoice_date,
                    currency,is_credit,status,booked)
                VALUES($id,'invoice',$source,$supplier,$name,$number,$date,'SEK',0,'registered',0);
                """, ("$id", i + 1), ("$source", $"demo-{i + 1}"), ("$supplier", $"demo-supplier-{supplier}"),
                ("$name", $"DEMO Leverantör {supplier}"), ("$number", $"DEMO-{i + 1:000}"), ("$date", Date(-70 + i * 8)));
            Execute("""
                INSERT INTO source_line(document_id,line_index,description,quantity,unit,unit_price,line_total)
                VALUES($id,0,$description,'100','st',$price,$total);
                """, ("$id", i + 1), ("$description", $"DEMO Material {article}"),
                ("$price", price.ToString(CultureInfo.InvariantCulture)),
                ("$total", (price * 100).ToString(CultureInfo.InvariantCulture)));
        }
        Execute("INSERT INTO build(product_id,quantity,date,note) VALUES(1,1,$date,'DEMO');", ("$date", Date(-1)));
        transaction.Commit();
    }
}
