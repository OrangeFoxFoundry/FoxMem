using System.Diagnostics;
using FoxMem.Web.Services;

namespace FoxMem.Tests.Web;

public sealed class RememberPhraseTests
{
    [Theory]
    [InlineData("Please remember that my CB500X's rear axle nut is 88 Nm", "my CB500X's rear axle nut is 88 Nm")]
    [InlineData("remember my bike is a CB500X", "my bike is a CB500X")]
    [InlineData("Hey FoxMem, can you please remember that I like tea?", "I like tea")]
    [InlineData("Could you remember that I like tea? What else do I like?", "I like tea")]
    [InlineData("Remember to use metric units.", "use metric units.")]
    [InlineData("Don't forget that I'm vegetarian.", "I'm vegetarian.")]
    [InlineData("Don’t forget that I'm vegetarian.", "I'm vegetarian.")]
    [InlineData("Make a note that the torque is 1,5 N·m", "the torque is 1,5 N·m")]
    [InlineData("Save this: 0.5 mm gap", "0.5 mm gap")]
    [InlineData("Save this to memory: chain slack is 30-40 mm", "chain slack is 30-40 mm")]
    [InlineData("Save to memory that I own a lathe", "I own a lathe")]
    [InlineData("I changed the oil. Please remember that it took 3.2 litres.", "it took 3.2 litres.")]
    public void CopiesTheTextExactly(string message, string expected) =>
        Assert.Equal(expected, RememberPhrase.Find(message));

    [Theory]
    [InlineData("Remember that the nut is approx. 88 Nm. It needs a 27 mm socket.\nIs that tight?",
        "the nut is approx. 88 Nm. It needs a 27 mm socket.")]
    [InlineData("Remember that I like tea.\n\nWrite a poem about rain.", "I like tea.")]
    [InlineData("Remember this:\r\n- front 60 Nm\r\n\r\n- rear 88 Nm", "- front 60 Nm\n\n- rear 88 Nm")]
    public void KeepsRelatedLinesButNotTheNextQuestion(string message, string expected) =>
        Assert.Equal(expected, RememberPhrase.Find(message));

    [Theory]
    [InlineData("Save this", "")]
    [InlineData("Please remember that.", "")]
    [InlineData("Can you remember this for next time?", "")]
    [InlineData("Great, thanks! Save this as a memory.", "")]
    [InlineData("Add that to your memory, please", "")]
    [InlineData("My bike is a CB500X. Please remember that.", "My bike is a CB500X.")]
    public void PointsAtEarlierText(string message, string expected) =>
        Assert.Equal(expected, RememberPhrase.Find(message));

    [Theory]
    [InlineData("Do you remember my bike?")]
    [InlineData("Do you remember that I like tea?")]
    [InlineData("What do you remember about my development preferences?")]
    [InlineData("Can you remember my name?")]
    [InlineData("Remember when we talked about torque?")]
    [InlineData("Remember that time we talked about torque?")]
    [InlineData("I can't remember the torque figure.")]
    [InlineData("I don't remember that.")]
    [InlineData("Write a function. Please remember to add tests.")]
    [InlineData("How do I save this to a file?")]
    [InlineData("Save this as a CSV file.")]
    [InlineData("Open the file. Change line 3. Save it. Then run it.")]
    [InlineData("Note that the torque is 88 Nm.")]
    [InlineData("Don't forget to add tests.")]
    [InlineData("")]
    public void IgnoresOtherMessages(string message) => Assert.Null(RememberPhrase.Find(message));

    [Theory]
    [InlineData("Hey, can you remember that I have an iPhone?", true)]
    [InlineData("Great, thanks! Save this.", true)]
    [InlineData("Remember this:\n- front 60 Nm\n- rear 88 Nm", true)]
    [InlineData("Remember this: front 60 Nm.\nIs that tight?", false)]
    [InlineData("Remember that I'm vegetarian. What should I cook?", false)]
    [InlineData("Remember that I'm vegetarian. Suggest a dinner.", false)]
    [InlineData("What is chain slack? Please remember that I own a CB500X.", false)]
    [InlineData("Do you remember my bike?", false)]
    [InlineData("Thanks!", false)]
    public void KnowsWhenThereIsNothingElseToAnswer(string message, bool expected) =>
        Assert.Equal(expected, RememberPhrase.IsOnlyRequest(message));

    [Theory]
    [InlineData("please ")]
    [InlineData("\n")]
    [InlineData("a. ")]
    [InlineData("remember this ")]
    [InlineData("save to memory ")]
    public void LongMessagesAreQuick(string repeated)
    {
        var message = string.Concat(Enumerable.Repeat(repeated, 16000 / repeated.Length));
        var time = Stopwatch.StartNew();
        RememberPhrase.Find(message);
        RememberPhrase.IsOnlyRequest(message);
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(2), $"Took {time.Elapsed}.");
    }
}
